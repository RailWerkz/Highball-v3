using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// Shaping a run of track (its Inspector's Shape rows), each one change to undo, the run laid again between its ends with what it had
/// (type, limit, name, rules, cant, rail, ties, look); never a junction's leg:
/// - Reverse: the same track, its segments running the other way (from its far end).
/// - Straighten: one straight from end to end.
/// - Smooth: two arcs from end to end, leaving and arriving the way it did (so the track either side carries on into it), the kinks
///   between gone; the sharpest curve before and after said in the Console.
/// - Grade: the run's far end held at the height a grade typed takes it to from its near end (both held: the solver grades between).
/// And Join near ends: every pair of free ends that nearly meet (Problems' check) joined, as one change.
public sealed partial class EditorScreen
{
    private readonly ImInputString _runGrade = new(12, ""u8);

    /// A run's parts, in order from its end A to its end B, each the way it's walked.
    private static List<Part> PartsFromA(List<TrackSegment> run, TrackNode a)
    {
        var parts = new List<Part>();
        var node = a;
        foreach (var segment in run)
        {
            parts.Add(segment.From == node ? segment.Part : segment.Part.Reversed());
            node = Other(segment, node);
        }

        return parts;
    }

    /// The sharpest curve in parts (its radius), or none where they're all straight.
    private static double? Sharpest(IEnumerable<Part> parts) =>
        parts.Select(p => p.Curve ? p.Radius : p.Spiral ? 1.0 / Math.Max(Math.Abs(p.K0), Math.Abs(p.K1)) : double.PositiveInfinity)
            .Where(r => !double.IsInfinity(r)).DefaultIfEmpty(double.NaN).Min() is var r && double.IsNaN(r) ? null : r;

    /// Why a run can't be shaped, or none.
    private string? Unshapeable(List<TrackSegment> run, TrackNode a, TrackNode b)
    {
        if (run.Exists(_world.Track.IsLeg))
            return "it's a junction's track";
        if (run.Exists(s => s.Building != 0))
            return "it's a building's own track";
        if (a == b)
            return "it runs round to itself";
        return null;
    }

    /// A run laid again as parts from one end to the other, keeping what it had; said, or why not.
    private void Relay(List<TrackSegment> run, TrackNode from, TrackNode to, List<Part> parts, string done, bool[]? inner = null)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var first = run[0];
        var ride = new SegmentRide(first.Cant, first.Rail, first.Ties, first.Look);
        BeginChange();
        _world.Track.TakeUp(run);
        LayChain(terrain.Source, parts, from, to, first.TrackType, inner, first.SpeedLimit, first.Name, osmSpeed: false, ruleSet: first.RuleSet, ride: ride, number: first.Number,
            paved: first.Paved);
        EndChange();
        _selectedRun = to.Segments.Count > 0 && from.Segments.Count > 0
            ? from.Segments.Select(s => RunOf(s)).FirstOrDefault(r => r.A == to || r.B == to).Segments
            : null;
        Say(done);
    }

    /// Why a run can't be shaped (Reverse, Straighten, Smooth), or null if it can.
    private string? ShapeRefused(List<TrackSegment> selected)
    {
        var (run, a, b) = RunOf(selected[0]);
        return Unshapeable(run, a, b);
    }

    /// The run turned round (its far end its first), laid again as one change.
    private void ReverseRun(List<TrackSegment> selected)
    {
        var (run, a, b) = RunOf(selected[0]);
        if (Unshapeable(run, a, b) is not null)
            return;
        var parts = PartsFromA(run, a);
        parts.Reverse();
        Relay(run, b, a, [.. parts.Select(p => p.Reversed())], $"{RunLabel(run)} reversed");
    }

    /// The run laid again straight between its ends, as one change.
    private void StraightenRun(List<TrackSegment> selected)
    {
        var (run, a, b) = RunOf(selected[0]);
        if (Unshapeable(run, a, b) is not null)
            return;
        var before = Sharpest(PartsFromA(run, a));
        Relay(run, a, b, [Part.Straight((a.X, a.Z), (b.X, b.Z))],
            $"{RunLabel(run)} straightened{(before is { } r ? $" (its sharpest curve was {CurveLabel(r)})" : "")}");
    }

    /// The run laid again as two smooth arcs between its ends (leaving and arriving as it does now), as one change.
    private void SmoothRun(List<TrackSegment> selected)
    {
        var (run, a, b) = RunOf(selected[0]);
        if (Unshapeable(run, a, b) is not null)
            return;
        var parts = PartsFromA(run, a);
        var (t1, t2) = (parts[0].DirectionAt(0.0), parts[^1].DirectionAt(1.0));
        var smooth = Biarc((a.X, a.Z), t1, (b.X, b.Z), t2, flatten: false);
        var (before, after) = (Sharpest(parts), Sharpest(smooth));
        string Shown(double? r) => r is { } v ? CurveLabel(v) : "straight";
        Relay(run, a, b, smooth, $"{RunLabel(run)} smoothed: sharpest curve {Shown(before)} before, {Shown(after)} after", smooth.Count == 2 ? [true, false] : null);
    }

    /// The run's Shape and Grade rows, in its Inspector.
    private void ShapeRows(List<TrackSegment> selected, float width)
    {
        var (run, a, b) = RunOf(selected[0]);
        if (_v5)
        {
            GradeRows(run, a, b, width);
            return;
        }

        Heading("Shape");
        var why = Unshapeable(run, a, b);
        ImGui.BeginDisabled(why is not null);
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (Press("Reverse##shape", third) && why is null)
            ReverseRun(selected);
        ImGui.SameLine();
        if (Press("Straighten##shape", third) && why is null)
            StraightenRun(selected);
        ImGui.SameLine();
        if (Press("Smooth##shape", third) && why is null)
            SmoothRun(selected);

        ImGui.EndDisabled();
        if (why is not null)
            ImGui.TextColored(TextDim.Float4, $"Not shaped: {why}");

        GradeRows(run, a, b, width);
    }

    /// A grade typed: the far end held where it takes it from the near end.
    private void GradeRows(List<TrackSegment> run, TrackNode a, TrackNode b, float width)
    {
        var length = run.Sum(s => s.Part.Length);
        if (length < 1.0)
            return;
        var grade = (_world.Track.NodeHeight(b) - _world.Track.NodeHeight(a)) / length * 100.0;
        if (!_form)
            Heading("Grade");
        Rows("##rungrade", [("From end A", string.Create(CultureInfo.InvariantCulture, $"{grade:0.00} %"))], width);
        if (_form)
            FormLabel("Held grade");
        ImGui.SetNextItemWidth(width * 0.45f);
        ImGui.InputText("##rungradebox", _runGrade, ImGuiInputTextFlags.CharsDecimal, null, IntPtr.Zero);
        ImGui.SameLine();
        if (Press("Set grade##rungrade", new float2(width * 0.55f - S(8f), 0f)))
        {
            if (!double.TryParse(_runGrade.ToString().Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var wanted) || Math.Abs(wanted) > 10.0)
                Say("Grade not set: type a grade in percent, -10 to 10", RailWerkz.Core.Logging.Log.Level.Warn);
            else
            {
                var start = _world.Track.NodeHeight(a);
                BeginChange();
                _world.Track.HoldNode(a, true, start);
                _world.Track.HoldNode(b, true, start + wanted / 100.0 * length);
                EndChange();
                Say(string.Create(CultureInfo.InvariantCulture, $"{RunLabel(run)} graded {wanted:0.00} % from end A: both ends held"));
            }
        }
    }

    /// Pieces shorter than this are tidied away (metres).
    private const double ShortPiece = 2.0;

    /// Every piece of track shorter than ShortPiece (in the track read in) beside a straight taken into that straight, as one change: the
    /// straight laid again from its far end to the piece's (keeping its kind, limit, name, signal rules and how it's built), the node
    /// between them gone. Not where that node's a joint, a tile's edge or more than two meet, where either is a junction's leg, or where
    /// the straight would then turn more than a kink at either end.
    private void TidyShortPieces()
    {
        if (_world.Terrain is not { } terrain)
            return;
        var track = _world.Track;
        var pieces = track.TileSegments.Values.SelectMany(s => s).Where(s => s.Part.Length < ShortPiece && !s.Leg && s.Building == 0 && !track.IsCrossed(s)).Distinct().ToList();
        var tidied = 0;
        BeginChange();
        foreach (var piece in pieces)
        {
            if (!track.Segments.ContainsKey(piece.Id))
                continue;
            foreach (var between in (TrackNode[])[piece.From, piece.To])
            {
                if (between.Segments.Count != 2 || between.CircuitJoint || between.Kind == NodeKind.TileEdge)
                    continue;
                var straight = between.Segments[0] == piece ? between.Segments[1] : between.Segments[0];
                if (!straight.Part.IsStraight || straight.Leg || straight.Building != 0 || track.IsCrossed(straight))
                    continue;
                var (from, to) = (Other(straight, between), Other(piece, between));
                var (dx, dz) = (to.X - from.X, to.Z - from.Z);
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length < ShortPiece || from == to)
                    continue;
                var way = (X: dx / length, Z: dz / length);
                // (The track on beyond each end, leaving it: in line with the new straight, within a kink.)
                bool InLine(TrackNode end, TrackSegment taken, double sign)
                {
                    if (end.Segments.Count != 2)
                        return true;
                    var on = end.Segments[0] == taken ? end.Segments[1] : end.Segments[0];
                    var (lx, lz) = Leaving(on, end);
                    return Math.Acos(Math.Clamp(sign * (lx * way.X + lz * way.Z), -1.0, 1.0)) * 180.0 / Math.PI <= KinkDegrees;
                }

                if (!InLine(from, straight, -1.0) || !InLine(to, piece, 1.0))
                    continue;
                track.TakeUp([piece, straight], [between]);
                var laid = track.LayChain(HeightAt(terrain.Source), [Part.Straight((from.X, from.Z), (to.X, to.Z))], from, to, straight.TrackType, null,
                    straight.SpeedLimit, straight.Name, straight.RuleSet, straight.Number);
                foreach (var segment in laid)
                {
                    track.SetRide(segment, new SegmentRide(straight.Cant, straight.Rail, straight.Ties, straight.Look));
                    track.SetPaved(segment, straight.Paved);
                }

                tidied++;
                break;
            }
        }

        EndChange();
        Say(tidied == 0 ? "No short pieces to tidy" : $"{tidied} short pieces taken into the straights beside them");
        CheckAllAgain();
    }

    /// Every pair of free ends that nearly meet (in the track read in) joined, each by two arcs, as one change.
    private void JoinNearEnds()
    {
        if (_world.Terrain is not { } terrain)
            return;
        var pairs = _problems.Where(p => p.Check == "Ends that nearly meet" && p.Thing is TrackNode).Select(p => (TrackNode)p.Thing!).ToList();
        var joined = 0;
        BeginChange();
        foreach (var end in pairs)
        {
            if (!_world.Track.Nodes.ContainsKey(end.Id) || !TakesTrack(end))
                continue;
            var other = _world.Track.Nodes.Values.Where(n => n != end && TakesTrack(n) && Math.Abs(n.X - end.X) < NearMissDistance && Math.Abs(n.Z - end.Z) < NearMissDistance)
                .MinBy(n => (n.X - end.X) * (n.X - end.X) + (n.Z - end.Z) * (n.Z - end.Z));
            if (other is null)
                continue;
            var (p1, t1) = EndOf(end);
            var (p2, out2) = EndOf(other);
            var join = Biarc(p1, t1, p2, (-out2.X, -out2.Z), flatten: false);
            LayChain(terrain.Source, join, end, other, end.Segments[0].TrackType, join.Count == 2 ? [true, false] : null, end.Segments[0].SpeedLimit,
                end.Segments[0].Name, osmSpeed: false, ruleSet: end.Segments[0].RuleSet, number: end.Segments[0].Number);
            joined++;
        }

        EndChange();
        Say(joined == 0 ? "No near ends to join" : $"{joined} pairs of near ends joined");
        CheckAllAgain();
    }

    /// Where a turnout's diverging route's centre is 13 ft from its straight route's (the fouling point), from its points; none for a
    /// diamond, or where they never get so far apart.
    private double? FoulingPoint(TrackJunction junction)
    {
        if (junction.Kind == JunctionKind.Diamond)
            return null;
        var routes = _world.Track.RoutesOf(junction);
        if (routes.Count < 2 || routes[0].Count == 0 || routes[1].Count == 0)
            return null;
        const double clear = 13.0 * Units.MetresPerFoot;
        var walked = 0.0;
        foreach (var part in routes[1])
        {
            var steps = Math.Max(1, (int)Math.Ceiling(part.Length / 0.25));
            for (var k = 0; k <= steps; k++)
            {
                var p = part.At(k / (double)steps);
                if (routes[0].Min(s => s.DistanceTo(p)) >= clear)
                    return walked + part.Length * k / steps;
            }

            walked += part.Length;
        }

        return null;
    }
}
