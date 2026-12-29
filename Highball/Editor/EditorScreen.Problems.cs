using System.Diagnostics;
using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;
using static Highball.World.TrackNetwork;

namespace Highball.Editor;

/// The Problems: every check's findings in the track that's read in (round the camera), each with how bad it is, what, and where; a
/// bottom tab listing them (filtered by check and by how bad), a click going to one and selecting it, F8 and Shift+F8 stepping through
/// them; each marked in the view (a pin in its colour, the one stepped to larger).
///
/// Checked a tile at a time, a little a frame (ProblemBudget), only what's read in: a tile's checked when it's read in, again when an
/// edit, undo or redo touches it or a tile beside it, and dropped when it's let go of. Check again checks every tile read in again (a
/// tile's grading, done in the background, can change its grades without an edit).
public sealed partial class EditorScreen
{
    private const string ProblemsWindow = "Problems";

    private enum Severity { Error, Warning }

    /// A finding: how bad, which check, what, where, and what it's about (to select).
    private sealed record Problem(Severity Severity, string Check, string Text, (double X, double Z) At, SelKind Kind, object? Thing);

    /// The checks, by name.
    private static readonly string[] ProblemChecks = ["No speed limit", "Too steep", "Ends that nearly meet", "Very short track", "Signal off its joint",
        "Faster than the curve allows", "Two signals one way at a joint", "Crossing approach short", "Line check",
        "Kink at a node", "Junction on a curve", "Diverging faster than its frog",
        "Speed changes without a sign", PavedUneven, .. MoreProblemChecks];

    /// The check that paved track lies as the surface over it does, and how far off it its rails may be (metres).
    private const string PavedUneven = "Surface uneven for paved track";
    private const double PavedOff = 0.05;

    /// How long a frame tiles are checked for (milliseconds).
    private const double ProblemBudget = 2.0;

    /// Free ends closer than this that aren't joined (metres); track shorter than this (metres).
    private const double NearMissDistance = 3.0, ShortTrack = 0.5;

    /// How far track may turn at a placed node before it's a kink (degrees).
    private const double KinkDegrees = 1.0;

    /// How near a speed sign or a range's end has to be to a change of limit to mark it (metres, along either axis).
    private const double SignReach = 60.0;

    /// How far a paved segment's rails are at most from the surface over them (metres), and where.
    private (double Off, (double X, double Z) At) UnevenOver(TrackSegment segment)
    {
        var worst = (Off: 0.0, At: segment.Part.At(0.5));
        var profile = _world.Track.ProfileOf(segment);
        var known = new Dictionary<RoadArea, List<(int A, int B, int C)>>();
        var steps = Math.Max(1, (int)Math.Ceiling(segment.Part.Length / 4.0));
        for (var k = 0; k <= steps; k++)
        {
            var at = segment.Part.At((double)k / steps);
            foreach (var area in _world.Roads.AreasNear(at, 0.0))
            {
                if (area.Corners.Length < 3)
                    continue;
                if (!known.TryGetValue(area, out var triangles))
                    known[area] = triangles = Outline.Triangles(area.Corners);
                if (Outline.HeightAt(area.Corners, triangles, at) is { } height && Math.Abs(profile.HeightAt((double)k / steps) + Crossings.RailTop - height) is var off && off > worst.Off)
                    worst = (off, at);
            }
        }

        return worst;
    }

    private bool _showProblems = true;
    private readonly Dictionary<Tile, List<Problem>> _problemsByTile = [];
    private readonly Queue<Tile> _problemQueue = new();
    private readonly HashSet<Tile> _problemQueued = [];

    /// Every problem found, in order (errors first), made again when a tile's results change; the one stepped to; the filters (errors and warnings both off till ticked).
    private List<Problem> _problems = [];
    private bool _problemsDirty;
    private int _problemAt = -1;
    private bool _showErrors, _showWarnings;
    private string? _problemCheck;

    /// What the checks last saw of the undo steps (an edit, undo or redo changes it).
    private (int, int, EditStep?, EditStep?) _problemsOf;

    /// What the last line check (Lines window) found, shown with the rest until the next one.
    private List<Problem> _lineProblems = [];

    // --- Keeping up with the track. ---

    /// Once a frame: tiles read in queued, tiles let go of dropped, tiles an edit touched queued again; then a little checking.
    private void UpdateProblems()
    {
        var track = _world.Track;
        var loaded = new HashSet<Tile>(track.TileSegments.Keys);
        loaded.UnionWith(track.TileSignals.Keys);
        foreach (var tile in loaded)
            if (!_problemsByTile.ContainsKey(tile))
                QueueProblems(tile);
        foreach (var tile in _problemsByTile.Keys.Where(t => !loaded.Contains(t)).ToList())
        {
            _problemsByTile.Remove(tile);
            _problemsDirty = true;
        }

        var now = (_undo.Count, _redo.Count, _undo.Count > 0 ? _undo[^1] : null, _redo.Count > 0 ? _redo[^1] : null);
        if (now != _problemsOf)
        {
            foreach (var step in (ReadOnlySpan<EditStep?>)[now.Item3, now.Item4])
                if (step?.Change is { } change)
                    foreach (var tile in change.Tiles())
                        for (var dj = -1; dj <= 1; dj++)
                            for (var di = -1; di <= 1; di++)
                                if (loaded.Contains(new Tile(tile.I + di, tile.J + dj)))
                                    QueueProblems(new Tile(tile.I + di, tile.J + dj));
            _problemsOf = now;
        }

        QueueFenceProblems(loaded);

        var clock = Stopwatch.StartNew();
        while (_problemQueue.Count > 0 && clock.Elapsed.TotalMilliseconds < ProblemBudget)
        {
            var tile = _problemQueue.Dequeue();
            _problemQueued.Remove(tile);
            if (!loaded.Contains(tile))
                continue;
            _problemsByTile[tile] = CheckTile(tile);
            _problemsDirty = true;
        }

        if (_problemsDirty)
        {
            var current = _problemAt >= 0 && _problemAt < _problems.Count ? _problems[_problemAt] : null;
            _problems = [.. _problemsByTile.Values.SelectMany(p => p).Concat(_lineProblems).OrderBy(p => p.Severity).ThenBy(p => p.Check).ThenBy(p => p.At.X).ThenBy(p => p.At.Z)];
            _problemAt = current is null ? -1 : _problems.FindIndex(p => p.Check == current.Check && p.At == current.At);
            _problemsDirty = false;
        }

        if (Bindings.Pressed("Problems.Previous"))
            StepProblem(-1);
        else if (Bindings.Pressed("Problems.Next"))
            StepProblem(1);
    }

    private void QueueProblems(Tile tile)
    {
        if (_problemQueued.Add(tile))
            _problemQueue.Enqueue(tile);
    }

    /// Every tile read in checked again.
    private void CheckAllAgain()
    {
        foreach (var tile in _world.Track.TileSegments.Keys.Concat(_world.Track.TileSignals.Keys))
            QueueProblems(tile);
    }

    // --- The checks. ---

    /// What's wrong in a tile: its runs (each counted in the tile of its lowest segment, so once), its segments, its free ends, its
    /// signals.
    private List<Problem> CheckTile(Tile tile)
    {
        var track = _world.Track;
        var found = new List<Problem>();
        var c = CultureInfo.InvariantCulture;
        if (track.TileSegments.TryGetValue(tile, out var segments))
        {
            // (Each run walked once in a tile, however many of its segments are in it.)
            var walked = new HashSet<TrackSegment>();
            foreach (var segment in segments)
            {
                // (A curve's limit above what its cant and the unbalance allowed carry it round at.)
                if (segment.Part.Curve && segment.SpeedLimit is { } limit && TrackCant.BalanceSpeed(segment.Part.Radius, TrackCant.Of(segment) + TrackCant.Unbalance) is var most &&
                    limit > most + 0.5)
                    found.Add(new Problem(Severity.Warning, "Faster than the curve allows",
                        string.Create(c, $"Segment {segment.Id} is {limit:0} mph; its curve ({TrackGeometry.DegreesOf(segment.Part.Radius):0.0}°, {TrackCant.Of(segment):0.0}\" cant) carries {Math.Floor(most):0} mph"),
                        segment.Part.At(0.5), SelKind.Run, new List<TrackSegment> { segment }));
                if (segment.Part.Length < ShortTrack)
                    found.Add(new Problem(Severity.Warning, "Very short track", string.Create(c, $"Segment {segment.Id} is {segment.Part.Length:0.00} m long"),
                        segment.Part.At(0.5), SelKind.Run, new List<TrackSegment> { segment }));
                if (segment.Paved != Paving.None && UnevenOver(segment) is var (off, where) && off > PavedOff)
                    found.Add(new Problem(Severity.Warning, PavedUneven, $"Segment {segment.Id}'s rails are {RailWerkz.Core.Settings.Units.Length(off)} off the surface over it",
                        where, SelKind.Run, new List<TrackSegment> { segment }));
                if (walked.Contains(segment))
                    continue;
                var (run, a, b) = RunOf(segment);
                walked.UnionWith(run);
                if (!segments.Contains(run.MinBy(s => s.Id)!))
                    continue;
                var middle = run[run.Count / 2].Part.At(0.5);
                var running = run[0].TrackType is not ("Yard" or "Industry");
                if (running && run.Any(s => s.SpeedLimit is null))
                    found.Add(new Problem(Severity.Warning, "No speed limit", $"{RunLabel(run)} has no speed limit", middle, SelKind.Run, run));
                var length = run.Sum(s => s.Part.Length);
                if (length > 1.0)
                {
                    var grade = Math.Abs(track.NodeHeight(b) - track.NodeHeight(a)) / length;
                    if (grade > GradeRules.Track.MaxGrade + 1e-4)
                        found.Add(new Problem(Severity.Warning, "Too steep", string.Create(c, $"{RunLabel(run)} is graded {grade * 100.0:0.00} %"), middle, SelKind.Run, run));
                }
            }

            // (A placed node two segments meet at that aren't in line (a kink): each node once, from its first segment's tile.)
            foreach (var node in segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct())
            {
                if (node.Made || node.Segments.Count != 2 || !segments.Contains(node.Segments[0]))
                    continue;
                var (ax, az) = Leaving(node.Segments[0], node);
                var (bx, bz) = Leaving(node.Segments[1], node);
                var turn = Math.Acos(Math.Clamp(-(ax * bx + az * bz), -1.0, 1.0)) * 180.0 / Math.PI;
                // (The limit changing here with no speed sign near and no speed range starting or ending here.)
                if (node.Segments[0].SpeedLimit is { } one && node.Segments[1].SpeedLimit is { } two && Math.Abs(one - two) > 0.5 &&
                    !Lines.Ranges.Any(r => Math.Abs(r.From.X - node.X) + Math.Abs(r.From.Z - node.Z) < SignReach || Math.Abs(r.To.X - node.X) + Math.Abs(r.To.Z - node.Z) < SignReach) &&
                    !(track.TileObjects.TryGetValue(tile, out var near) && near.Values.Any(o => o.Kind == ObjectKind.Sign && o.Model == SignMeshes.SpeedSign &&
                                                                                             Math.Abs(o.X - node.X) + Math.Abs(o.Z - node.Z) < SignReach)))
                    found.Add(new Problem(Severity.Warning, "Speed changes without a sign", string.Create(c, $"Node {node.Id}: {one:0} to {two:0} mph, no speed sign or range here"),
                        (node.X, node.Z), SelKind.Node, node));
                if (turn > KinkDegrees)
                    found.Add(new Problem(Severity.Warning, "Kink at a node", string.Create(c, $"Node {node.Id}: the track turns {turn:0.0}° there"), (node.X, node.Z), SelKind.Node, node));
            }

            // (Free ends near another free end they aren't joined to: each pair once, from the lower node's tile.)
            var ends = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(TakesTrack).Distinct().ToList();
            if (ends.Count > 0)
            {
                var others = new List<TrackNode>();
                for (var dj = -1; dj <= 1; dj++)
                    for (var di = -1; di <= 1; di++)
                        if (track.TileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var near))
                            others.AddRange(near.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(TakesTrack));
                foreach (var end in ends)
                    foreach (var other in others.Distinct())
                    {
                        if (other.Id <= end.Id)
                            continue;
                        var d = Math.Sqrt((other.X - end.X) * (other.X - end.X) + (other.Z - end.Z) * (other.Z - end.Z));
                        if (d < NearMissDistance)
                            found.Add(new Problem(Severity.Warning, "Ends that nearly meet",
                                string.Create(c, $"Free ends {end.Id} and {other.Id} are {d:0.00} m apart, not joined"), (end.X, end.Z), SelKind.Node, end));
                    }
            }
        }

        if (track.TileSignals.TryGetValue(tile, out var signals))
            foreach (var twins in signals.Values.GroupBy(s => (s.Joint, s.Facing)).Where(g => g.Count() > 1))
                if (track.Nodes.TryGetValue(twins.Key.Joint, out var joint))
                    found.Add(new Problem(Severity.Warning, "Two signals one way at a joint",
                        $"Signals {string.Join(", ", twins.Select(s => s.Id))} at joint {joint.Id} face the same way", (joint.X, joint.Z), SelKind.Signal, twins.First()));

        // (Junctions: a turnout's straight route curving (its points on a curve), and a diverging leg's limit above its frog's speed.)
        if (track.TileJunctions.TryGetValue(tile, out var junctions))
            foreach (var junction in junctions.Values.Where(j => j.Kind != JunctionKind.Diamond))
            {
                var routes = track.RoutesOf(junction);
                if (routes.Count > 0 && routes[0].Any(p => p.Curve || p.Spiral))
                    found.Add(new Problem(Severity.Warning, "Junction on a curve", $"Junction {junction.Name ?? junction.Id.ToString(c)}'s straight route curves",
                        _world.Track.WhereIs(junction), SelKind.Junction, junction));
                if (junction.Number <= 0)
                    continue;
                var frog = Sim.Interlocking.TurnoutSpeed(junction.Number);
                var legs = junction.Legs.Select(id => track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>().ToList();
                // (Its diverging track: the legs that curve.)
                if (legs.Count > 1 && legs.Where(s => s.Part.Curve || s.Part.Spiral).Where(s => s.SpeedLimit is { } mph && mph > frog + 0.5).Select(s => s.SpeedLimit!.Value).DefaultIfEmpty().Max() is var fast and > 0)
                    found.Add(new Problem(Severity.Warning, "Diverging faster than its frog",
                        string.Create(c, $"Junction {junction.Name ?? junction.Id.ToString(c)}: diverging track is {fast:0} mph; a No. {junction.Number} frog takes {frog:0} mph"),
                        _world.Track.WhereIs(junction), SelKind.Junction, junction));
            }

        // (A crossing's approach circuit starting closer than its warning time at the track's speed.)
        if (track.TileObjects.TryGetValue(tile, out var objects))
            foreach (var crossing in objects.Values.Where(o => o.Kind == ObjectKind.Crossing))
                for (var k = 0; k + 1 < crossing.Circuits.Length; k += 2)
                {
                    var start = (crossing.Circuits[k], crossing.Circuits[k + 1]);
                    var d = Math.Sqrt((start.Item1 - crossing.X) * (start.Item1 - crossing.X) + (start.Item2 - crossing.Z) * (start.Item2 - crossing.Z));
                    if (track.SegmentsNear(start, 5.0).Select(s => s.SpeedLimit).Where(v => v is not null).DefaultIfEmpty(null).Max() is not { } mph)
                        continue;
                    var needed = mph * RailWerkz.Core.Settings.Units.MetresPerMile / 3600.0 * Sim.CrossingCircuits.WarningTime;
                    if (d < needed - 1.0)
                        found.Add(new Problem(Severity.Warning, "Crossing approach short",
                            $"Crossing {crossing.Id}'s approach starts {RailWerkz.Core.Settings.Units.Length(d)} out; {mph:0} mph needs {RailWerkz.Core.Settings.Units.Length(needed)}",
                            start, SelKind.Object, crossing));
                }

        if (track.TileSignals.TryGetValue(tile, out signals))
            foreach (var signal in signals.Values)
                if (!track.Nodes.TryGetValue(signal.Joint, out var joint) || !joint.CircuitJoint)
                {
                    var at = joint is null ? (0.0, 0.0) : (joint.X, joint.Z);
                    found.Add(new Problem(Severity.Error, "Signal off its joint",
                        joint is null ? $"Signal {signal.Id}'s joint {signal.Joint} is gone" : $"Signal {signal.Id} stands at node {signal.Joint}, which isn't a joint", at,
                        SelKind.Signal, signal));
                }

        MoreChecks(tile, found);
        return found;
    }

    // --- Going to one. ---

    private bool ProblemShown(Problem p) =>
        (p.Severity == Severity.Error ? _showErrors : _showWarnings) && (_problemCheck is null || p.Check == _problemCheck);

    /// The next (or previous) problem shown, gone to.
    private void StepProblem(int way)
    {
        if (_problems.Count == 0)
            return;
        var k = _problemAt;
        for (var n = 0; n < _problems.Count; n++)
        {
            k = ((k + way) % _problems.Count + _problems.Count) % _problems.Count;
            if (ProblemShown(_problems[k]))
            {
                GoToProblem(k);
                return;
            }
        }
    }

    /// A problem gone to: the view taken there and what it's about selected (if it's still there).
    private void GoToProblem(int k)
    {
        _problemAt = k;
        var problem = _problems[k];
        ClearSelection();
        switch (problem.Thing)
        {
            case List<TrackSegment> run when run.Count > 0 && _world.Track.Segments.ContainsKey(run[0].Id): _selectedRun = RunOf(run[0]).Segments; break;
            case TrackNode node when _world.Track.Nodes.ContainsKey(node.Id): _selected = node; break;
            case TrackSignal signal when _world.Track.Signals.ContainsKey(signal.Id): _selectedSignal = signal; break;
            case RouteObject routeObject when _world.Track.Objects.ContainsKey(routeObject.Id): _selectedObject = routeObject; break;
            case TrackJunction junction when _world.Track.Junctions.ContainsKey(junction.Id): _selectedJunction = junction; break;
            case Fence fence when _world.Fences.Items.ContainsKey(fence.Id): (_tool, _fencePicked) = (Tool.Fence, fence.Id); break;
        }

        if (problem.At != (0.0, 0.0))
            GoTo(problem.At);
        _editSelectedNext = true;
    }

    // --- The tab. ---

    private void DrawProblems()
    {
        var c = CultureInfo.InvariantCulture;
        var errors = _problems.Count(p => p.Severity == Severity.Error);
        var warnings = _problems.Count - errors;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), S(Flat ? 1f : 3f)));
        ImGui.Checkbox(string.Create(c, $"Errors ({errors:N0})##problemerrors"), ref _showErrors);
        ImGui.SameLine(0f, S(14f));
        ImGui.Checkbox(string.Create(c, $"Warnings ({warnings:N0})##problemwarnings"), ref _showWarnings);
        ImGui.SameLine(0f, S(14f));
        ImGui.SetNextItemWidth(S(200f));
        if (ImGui.BeginCombo("##problemcheck", _problemCheck ?? "Every check"))
        {
            if (ImGui.Selectable("Every check", _problemCheck is null))
                _problemCheck = null;
            foreach (var check in ProblemChecks)
                if (ImGui.Selectable(check, _problemCheck == check))
                    _problemCheck = check;
            ImGui.EndCombo();
        }

        SameRow("Check again", S(14f));
        if (Press("Check again##problems"))
            CheckAllAgain();
        SameRow("Join near ends", S(14f));
        ImGui.BeginDisabled(!_problems.Exists(p => p.Check == "Ends that nearly meet"));
        if (Press("Join near ends##problemsjoin"))
            JoinNearEnds();
        ImGui.EndDisabled();
        SameRow("Tidy short pieces", S(14f));
        ImGui.BeginDisabled(!_problems.Exists(p => p.Check is "Very short track" or "Overlapping track" or "Curve too sharp for its track"));
        if (Press("Tidy short pieces##problemstidy"))
            TidyShortPieces();
        ImGui.EndDisabled();
        SameRow("Fix curve speeds", S(14f));
        ImGui.BeginDisabled(!_problems.Exists(p => p.Check == "Faster than the curve allows"));
        if (Press("Fix curve speeds##problemscurves"))
            FixCurveSpeeds();
        ImGui.EndDisabled();
        SameRow("Fix diverging speeds", S(14f));
        ImGui.BeginDisabled(!_problems.Exists(p => p.Check == "Diverging faster than its frog"));
        if (Press("Fix diverging speeds##problemsfrogs"))
            FixDivergingSpeeds();
        ImGui.EndDisabled();
        SameRow("Previous (Shift+F8)", S(14f));
        ImGui.BeginDisabled(_problems.Count == 0);
        if (Press(Bindings.Shortcut("Problems.Previous") is { Length: > 0 } back ? $"Previous ({back})##problemprev" : "Previous##problemprev"))
            StepProblem(-1);
        ImGui.SameLine();
        if (Press(Bindings.Shortcut("Problems.Next") is { Length: > 0 } next ? $"Next ({next})##problemnext" : "Next##problemnext"))
            StepProblem(1);
        ImGui.EndDisabled();
        ImGui.PopStyleVar();

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV;
        if (!ImGui.BeginTable("##problemlist", 3, flags, new float2(0f, 0f)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, S(_v4 ? 12f : 70f));
        ImGui.TableSetupColumn("Check", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Problem", ImGuiTableColumnFlags.WidthStretch, 3f);
        HeadersRow();
        // (Only the rows in sight drawn, the rest just their height.)
        var shown = new List<int>();
        for (var k = 0; k < _problems.Count; k++)
            if (ProblemShown(_problems[k]))
                shown.Add(k);
        var rowHeight = ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2f;
        var firstRow = Math.Max((int)(ImGui.GetScrollY() / rowHeight) - 2, 0);
        var lastRow = firstRow + (int)(ImGui.GetWindowHeight() / rowHeight) + 4;
        for (var row = 0; row < shown.Count; row++)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
            if (row < firstRow || row > lastRow)
                continue;
            var k = shown[row];
            var problem = _problems[k];
            ImGui.TableNextColumn();
            // (EDITOR_V4: a square in its colour.)
            if (_v4)
            {
                var at = ImGui.GetCursorScreenPos() + new float2(0f, (ImGui.GetTextLineHeight() - S(Flat ? 7f : 9f)) * 0.5f);
                ImGui.GetWindowDrawList().AddRectFilled(at, at + new float2(S(Flat ? 7f : 9f), S(Flat ? 7f : 9f)), problem.Severity == Severity.Error ? Stop : Approach);
            }
            else
                ImGui.TextColored(ProblemColor(problem.Severity).Float4, problem.Severity == Severity.Error ? "Error" : "Warning");
            ImGui.TableNextColumn();
            ImGui.TextColored(TextDim.Float4, problem.Check);
            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{problem.Text}##problem{k}", k == _problemAt, ImGuiSelectableFlags.SpanAllColumns))
                GoToProblem(k);
        }

        // (A marker clicked in the view: its row brought into sight, in the middle.)
        if (_scrollToProblem)
        {
            _scrollToProblem = false;
            if (shown.IndexOf(_problemAt) is var at and >= 0)
                ImGui.SetScrollY(MathF.Max(0f, at * rowHeight - ImGui.GetWindowHeight() * 0.5f));
        }

        ImGui.EndTable();
    }

    /// Every curve found faster than it allows (in the track read in) fixed, as one change: cant typed on its run back to Auto, spirals put in where it can have them (so
    /// it's canted for its speed); then any curve of those still too fast for its cant has its limit lowered to what it carries (to 5 mph).
    private void FixCurveSpeeds()
    {
        if (_world.Terrain is not { } terrain)
            return;
        var track = _world.Track;
        var curves = _problems.Where(p => p.Check == "Faster than the curve allows" && p.Thing is List<TrackSegment> { Count: > 0 }).Select(p => ((List<TrackSegment>)p.Thing!)[0]).ToList();
        var (spiralled, lowered) = (0, 0);
        var checking = new List<TrackSegment>();
        BeginChange();
        foreach (var segment in curves)
        {
            if (!track.Segments.ContainsKey(segment.Id))
                continue;
            var run = RunOf(segment).Segments;
            // (Cant typed on it back to Auto: worked out for its speed.)
            foreach (var s in run.Where(s => s.Cant is not null))
                track.SetRide(s, new SegmentRide(null, s.Rail, s.Ties, s.Look));
            if (SpiralsWorkedOut(run) is { } spirals)
            {
                checking.AddRange(LaySpirals(segment, spirals, terrain.Source));
                spiralled++;
            }
            else
                checking.Add(segment);
        }

        foreach (var segment in checking)
            if (track.Segments.ContainsKey(segment.Id) && segment.Part.Curve && segment.SpeedLimit is { } limit &&
                TrackCant.BalanceSpeed(segment.Part.Radius, TrackCant.Of(segment) + TrackCant.Unbalance) is var most && limit > most + 0.5)
            {
                track.SetSpeedLimit(segment, Math.Max(5.0, Math.Floor(most / 5.0) * 5.0));
                lowered++;
            }

        EndChange();
        Say(spiralled + lowered == 0 ? "No curve speeds to fix" : $"{spiralled} curves given spirals, {lowered} limits lowered");
        CheckAllAgain();
    }

    /// Every junction's diverging track faster than its frog (in the track read in) given its frog's speed, as one change.
    private void FixDivergingSpeeds()
    {
        var track = _world.Track;
        var junctions = _problems.Where(p => p.Check == "Diverging faster than its frog" && p.Thing is TrackJunction).Select(p => (TrackJunction)p.Thing!).ToList();
        var fixedLegs = 0;
        BeginChange();
        foreach (var junction in junctions)
        {
            if (!track.Junctions.ContainsKey(junction.Id) || junction.Number <= 0)
                continue;
            var frog = Sim.Interlocking.TurnoutSpeed(junction.Number);
            foreach (var leg in junction.Legs.Select(id => track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>())
                if ((leg.Part.Curve || leg.Part.Spiral) && leg.SpeedLimit is { } mph && mph > frog + 0.5)
                {
                    track.SetSpeedLimit(leg, frog);
                    fixedLegs++;
                }
        }

        EndChange();
        Say(fixedLegs == 0 ? "No diverging speeds to fix" : $"{fixedLegs} diverging legs set to their frog's speed");
        CheckAllAgain();
    }

    private static Rgba ProblemColor(Severity severity) => severity == Severity.Error ? Stop : Rgba.Hex(0xE8B04A);

    // --- Marked in the view. ---

    /// Each marker's head on screen as last drawn (the problem's place in the list, and where), for a click on one.
    private readonly List<(int Problem, float2 Head)> _problemHeads = [];

    /// How near a marker's head the pointer has to be to take it (pixels).
    private const float MarkerPickPixels = 9f;

    /// Set when a marker's clicked, so the Problems list scrolls to its row once.
    private bool _scrollToProblem;

    /// A click on a marker's head (the nearest, if several): that problem stepped to, its row in the Problems list shown and scrolled to;
    /// true if one was, the click then the marker's, not the tool's.
    private bool ProblemMarkerClicked(bool over)
    {
        if (!over || _fly.Looking || !_showProblems || !_problemMarkers || _problemHeads.Count == 0 || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        var mouse = ImGui.GetIO().MousePos;
        var (best, nearest) = (-1, S(MarkerPickPixels));
        foreach (var (k, head) in _problemHeads)
            if (Distance(head, mouse) is var d && d < nearest && k < _problems.Count)
                (best, nearest) = (k, d);
        if (best < 0)
            return false;
        GoToProblem(best);
        (_scrollToProblem, _focusProblems) = (true, true);
        return true;
    }

    /// A pin over each problem shown that's in sight (3D): a stem and a head in its colour, the one stepped to larger.
    private void DrawProblemMarkers(ImDrawListPtr draw)
    {
        if (!_world3D || _problems.Count == 0 || _world.Terrain is not { } terrain)
            return;
        var source = terrain.Source;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        draw.PushClipRect(min, max, true);
        _problemHeads.Clear();
        var mouse = ImGui.GetIO().MousePos;
        var hovered = -1;
        for (var k = 0; k < _problems.Count; k++)
        {
            var problem = _problems[k];
            if (!ProblemShown(problem) || problem.At == (0.0, 0.0))
                continue;
            if (Project(Lifted(source, problem.At, 0.3), origin, size) is not { } foot)
                continue;
            var current = k == _problemAt;
            var height = S(current ? 34f : 22f);
            var head = foot - new float2(0f, height);
            var color = ProblemColor(problem.Severity);
            // (EDITOR_V5: a small round mark over it, an exclamation mark in it.)
            if (_v5)
            {
                var round = S(current ? 9.5f : 7f);
                head = foot - new float2(0f, S(4f) + round);
                draw.AddCircleFilled(head, round, Chrome);
                draw.AddCircle(head, round, color, 0, S(current ? 2f : 1.4f));
                draw.AddLine(head - new float2(0f, round * 0.52f), head + new float2(0f, round * 0.12f), color, S(current ? 2f : 1.6f));
                draw.AddCircleFilled(head + new float2(0f, round * 0.5f), S(current ? 1.3f : 1f), color);
                _problemHeads.Add((k, head));
                if (Distance(head, mouse) < S(MarkerPickPixels))
                    hovered = k;
                continue;
            }

            draw.AddLine(foot, head, color, S(current ? 2.5f : 1.5f));
            draw.AddCircleFilled(head, S(current ? 7f : 4.5f), color);
            draw.AddCircle(head, S(current ? 7f : 4.5f), Rgba.Hex(0x101114), 0, 1f);
            _problemHeads.Add((k, head));
            if (Distance(head, mouse) < S(MarkerPickPixels))
                hovered = k;
        }

        draw.PopClipRect();
        if (hovered >= 0 && !Keyboard.PointerBlocked && !_fly.Looking)
            ImGui.SetTooltip($"{_problems[hovered].Check}: {_problems[hovered].Text}");
    }
}
