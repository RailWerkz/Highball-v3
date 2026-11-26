using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Track tool: its window, with what clicking in the 3D view lays (a straight or a curve) or does (join two ends), and laying.
///
/// Laying: the first click starts a line where the pointer is (on a guide, if it's snapped to one); every click after adds to it, a
/// straight or a curve from where it got to (the window's choice, which can change as it goes), and it carries on until Enter finishes
/// it. Delete throws away the line being laid. A curve leaves the line along the way it was going (no kink) and bends round to where the
/// pointer is, at whole degrees of curvature (1 to 12; arc definition, a 100 ft arc turning that many degrees). Backspace takes the last
/// point off. Join waits until no line's being laid. The free ends of the track laid (nodes with one segment) are marked as Join marks
/// them, and the pointer snaps to them: a line started or finished at one carries on from that node.
///
/// Joining: every free end is marked (a ring and a dot); click one, then another, and the track each is on is lit and the join between
/// them shown: two arcs meeting smoothly, leaving the first end and arriving at the second along the way the track goes there (a biarc).
/// Enter lays it; Backspace takes the ends off, the second first; Delete lets both go.
///
/// Finished, a line's split at every tile edge it crosses and laid as segments between nodes (the track database), so every segment is
/// in one tile (and so one region), and saved to its region's TrackDatabase.xml straight away.
public sealed partial class EditorScreen
{
    private enum TrackPage { Lay, Junctions, Edit }
    private enum TrackMode { Straight, Curve, Join }
    private enum Junction { Turnout, Wye, Crossover, DoubleCrossover, Diamond }
    private TrackPage _trackPage = TrackPage.Lay;
    private TrackMode _trackMode = TrackMode.Straight;

    /// What was being laid before Join was chosen in the middle of a line, to go back to once the join's laid.
    private TrackMode _modeBeforeJoin = TrackMode.Straight;
    private Junction _junction = Junction.Turnout;
    private int _turnoutNumber = 10;
    private int _diamondAngle = 90;
    private bool _junctionMirrored;

    /// The junctions in the list, each with its name.
    private static readonly (Junction Kind, string Name)[] Junctions =
        [(Junction.Turnout, "Turnout"), (Junction.Wye, "Wye"), (Junction.Crossover, "Crossover"), (Junction.DoubleCrossover, "Double crossover"), (Junction.Diamond, "Diamond")];

    /// A diamond's crossing angles, degrees.
    private static readonly int[] DiamondAngles = [90, 60, 45, 30, 20, 15];

    /// The kinds of track a segment can be, and which new track's laid as.
    private static readonly string[] TrackTypes = ["Main", "Branch", "Siding", "Yard", "Industry"];
    private string _trackType = "Main";

    /// Turnout numbers (the frog's 1 in N).
    private static readonly int[] TurnoutNumbers = [6, 8, 9, 10, 11, 12, 15, 20];

    /// The part to the pointer last drawn, for the window to show a curve's degrees and radius.
    private Part? _preview;

    /// A segment's shape: a straight from From to To, or a curve round Centre at Radius from angle Start turning Sweep (radians, the
    /// angle of x east, z south from the centre; signed the way it turns), Degrees of curvature. The route's metres: x east, z south
    /// (minus north), from the projection's origin.
    private sealed record Part(bool Curve, (double X, double Z) From, (double X, double Z) To, (double X, double Z) Centre, double Radius,
        double Start, double Sweep, int Degrees)
    {
        public static Part Straight((double X, double Z) from, (double X, double Z) to) => new(false, from, to, default, 0.0, 0.0, 0.0, 0);

        /// Where it is a share t (0 to 1) of the way along.
        public (double X, double Z) At(double t)
        {
            if (!Curve)
                return (From.X + (To.X - From.X) * t, From.Z + (To.Z - From.Z) * t);
            var a = Start + Sweep * t;
            return (Centre.X + Radius * Math.Cos(a), Centre.Z + Radius * Math.Sin(a));
        }

        public double Length => Curve ? Math.Abs(Sweep) * Radius : Math.Sqrt((To.X - From.X) * (To.X - From.X) + (To.Z - From.Z) * (To.Z - From.Z));

        /// The way it's going at its end (a unit vector), if it's long enough to have one.
        public (double X, double Z)? EndDirection()
        {
            if (Curve)
            {
                var a = Start + Sweep;
                var s = Math.Sign(Sweep);
                return (-Math.Sin(a) * s, Math.Cos(a) * s);
            }

            var length = Length;
            return length < 1e-6 ? null : ((To.X - From.X) / length, (To.Z - From.Z) / length);
        }

        /// The way it's going at its start (a unit vector), if it's long enough to have one.
        public (double X, double Z)? StartDirection()
        {
            if (Curve)
            {
                var s = Math.Sign(Sweep);
                return (-Math.Sin(Start) * s, Math.Cos(Start) * s);
            }

            var length = Length;
            return length < 1e-6 ? null : ((To.X - From.X) / length, (To.Z - From.Z) / length);
        }

        /// The same part, the other way round.
        public Part Reversed() => Curve ? this with { From = To, To = From, Start = Start + Sweep, Sweep = -Sweep } : Straight(To, From);

        /// The part between two shares of the way along it.
        public Part Between(double t0, double t1) => Curve
            ? this with { From = At(t0), To = At(t1), Start = Start + Sweep * t0, Sweep = Sweep * (t1 - t0) }
            : Straight(At(t0), At(t1));

        /// The part from one place through another to a third: a curve on the circle through all three, or a straight if they're in a
        /// line.
        public static Part Through((double X, double Z) from, (double X, double Z) mid, (double X, double Z) to)
        {
            var (bx, bz) = (mid.X - from.X, mid.Z - from.Z);
            var (cx, cz) = (to.X - from.X, to.Z - from.Z);
            var d = 2.0 * (bx * cz - bz * cx);
            var chord = Math.Sqrt(cx * cx + cz * cz);
            if (Math.Abs(d) < 1e-9 * Math.Max(1.0, chord * chord))
                return Straight(from, to);
            var (b2, c2) = (bx * bx + bz * bz, cx * cx + cz * cz);
            var centre = (X: from.X + (cz * b2 - bz * c2) / d, Z: from.Z + (bx * c2 - cx * b2) / d);
            var radius = Math.Sqrt((from.X - centre.X) * (from.X - centre.X) + (from.Z - centre.Z) * (from.Z - centre.Z));
            var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
            static double Round(double a) => ((a % Math.Tau) + Math.Tau) % Math.Tau;
            var toEnd = Round(Math.Atan2(to.Z - centre.Z, to.X - centre.X) - start);
            var toMid = Round(Math.Atan2(mid.Z - centre.Z, mid.X - centre.X) - start);
            // (The way round that passes the middle.)
            var sweep = toMid < toEnd ? toEnd : toEnd - Math.Tau;
            return new Part(true, from, to, centre, radius, start, sweep, (int)Math.Round(1746.375 / radius));
        }
    }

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

    /// Radius in metres of a curve of so many degrees (arc definition: 5729.58 ft over the degrees).
    private static double RadiusOf(int degrees) => 1746.375 / degrees;

    private const int MinDegrees = 1, MaxDegrees = 12;

    private bool Laying => _layStart is not null;

    /// The Track window: Lay, Junctions and Edit across the top (not to be left while a line's being laid), then the page chosen.
    private void DrawTrackWindow()
    {
        var width = S(340f);
        ImGui.SetNextWindowPos(_viewport.Min + new float2(S(12f), S(56f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var shown = true;
        var open = ImGui.Begin("Track", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize);
        ImGui.PopStyleVar();
        if (!shown)
            _tool = Tool.Look;
        if (!open)
        {
            ImGui.End();
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        ImGui.BeginDisabled(Laying);
        if (Segment("Lay", _trackPage == TrackPage.Lay, third, Accent))
            _trackPage = TrackPage.Lay;
        ImGui.SameLine();
        if (Segment("Junctions", _trackPage == TrackPage.Junctions, third, Accent))
            _trackPage = TrackPage.Junctions;
        ImGui.SameLine();
        if (Segment("Edit", _trackPage == TrackPage.Edit, third, Accent))
            _trackPage = TrackPage.Edit;
        ImGui.EndDisabled();

        switch (_trackPage)
        {
            case TrackPage.Lay:
                Section("Segment");
                if (Segment("Straight", _trackMode == TrackMode.Straight, third, Accent))
                    _trackMode = TrackMode.Straight;
                ImGui.SameLine();
                if (Segment("Curve", _trackMode == TrackMode.Curve, third, Accent))
                    _trackMode = TrackMode.Curve;
                ImGui.SameLine();
                if (Segment("Join", _trackMode == TrackMode.Join, third, Accent) && _trackMode != TrackMode.Join)
                    (_modeBeforeJoin, _trackMode) = (_trackMode, TrackMode.Join);

                Section("Track type");
                ImGui.SetNextItemWidth(width);
                if (ImGui.BeginCombo("##tracktype", _trackType))
                {
                    foreach (var type in TrackTypes)
                        if (ImGui.Selectable(type, type == _trackType))
                            _trackType = type;
                    ImGui.EndCombo();
                }

                // (While a curve's being drawn to the pointer: its degrees and radius.)
                if (_trackMode == TrackMode.Curve && Laying && _preview is { Curve: true } curve)
                {
                    var imperial = RailWerkz.Core.Settings.Settings.Current.Units == RailWerkz.Core.Settings.UnitSystem.Imperial;
                    var c = CultureInfo.InvariantCulture;
                    Section("Curve");
                    ImGui.TextColored(TextDim.Float4, imperial ? string.Create(c, $"{curve.Degrees}°   R {curve.Radius / 0.3048:0} ft") : string.Create(c, $"{curve.Degrees}°   R {curve.Radius:0} m"));
                }
                break;

            case TrackPage.Edit:
                DrawNodeDetails(width);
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
        if (_tool != Tool.Track || !_world3D || _terrain is not { } terrain)
        {
            _joinEnds.Clear();
            EndDrag();
            return;
        }

        var source = terrain.Source;
        if (_trackPage != TrackPage.Edit)
            EndDrag();
        if (_trackPage != TrackPage.Lay)
        {
            _joinEnds.Clear();
            if (_trackPage == TrackPage.Edit)
                EditInput(over, source);
            return;
        }

        if (_trackMode == TrackMode.Join)
        {
            JoinInput(over, source);
            return;
        }

        _joinEnds.Clear();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
            FinishLine(source);
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && Laying)
            DiscardLine();

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && Laying)
            BackOne();

        // (Near a free end of the track laid, the pointer's on it, as Join marks them, over any guide.)
        TrackNode? end = null;
        var (min, max) = _viewport;
        if (over && !StraightLocked)
        {
            end = EndUnderPointer(io.MousePos, source, min, max - min);
            if (end is { } e)
            {
                var (wx, wz) = FromRoute(source, (e.X, e.Z));
                _pointerGround = (wx, source.HeightAt(wx, wz), wz);
                _snapAt = Project(Ground(source, (e.X, e.Z)), min, max - min);
                _snapIsEnd = true;
            }
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;

        var at = end is { } node ? (node.X, node.Z) : ToRoute(source, ground.X, ground.Z);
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
            BeginChange();
            _change!.Discarded = (_layStart!.Value, [.. _laying], _layFrom, [.. _layingTo]);
            EndChange();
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
    /// it go (or with none, throws the line away).
    private void JoinInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var typing = io.WantTextInput;
        // (Ends that aren't free any more since they were picked aren't kept.)
        _joinEnds.RemoveAll(e => !IsFreeEnd(e));
        if (!typing && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
        {
            if (Laying && _joinEnds.Count == 0)
                FinishLine(source);
            else
                AcceptJoin(source);
        }

        if (!typing && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_joinEnds.Count > 0 || !Laying)
                _joinEnds.Clear();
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

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _joinEnds.Count >= (Laying ? 1 : 2))
            return;
        var (min, max) = _viewport;
        if (EndUnderPointer(io.MousePos, source, min, max - min) is { } end && !_joinEnds.Contains(end))
            _joinEnds.Add(end);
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

    /// The curve leaving a place along a way (a unit vector) and bending round towards a point: the circle through both at the
    /// nearest whole degree of curvature, ending where the point is seen from its centre.
    private static Part CurveTo((double X, double Z) from, (double X, double Z) t, (double X, double Z) to)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var (nx, nz) = (-t.Z, t.X);
        var h = dx * nx + dz * nz;
        // (Straight ahead it'd be a radius past any degree: the gentlest, bending towards whichever side it's on.)
        var radius = Math.Abs(h) < 1e-6 ? double.MaxValue : (dx * dx + dz * dz) / (2.0 * Math.Abs(h));
        var degrees = Math.Clamp((int)Math.Round(1746.375 / radius), MinDegrees, MaxDegrees);
        radius = RadiusOf(degrees);
        var side = h >= 0 ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var end = Math.Atan2(to.Z - centre.Z, to.X - centre.X);
        // (The way round it turns: the way the line was going.)
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = end - start;
        if (turn >= 0)
            while (sweep <= 0) sweep += Math.Tau;
        else
            while (sweep >= 0) sweep -= Math.Tau;
        sweep = Math.Clamp(sweep, -Math.Tau * 0.98, Math.Tau * 0.98);
        var part = new Part(true, from, default, centre, radius, start, sweep, degrees);
        return part with { To = part.At(1.0) };
    }

    /// The line laid so far, finished: split at the tile edges it crosses and laid as segments, from the node it started at (if it
    /// did) to the node it finished at (if it did); then laying starts afresh.
    private void FinishLine(TerrainSource source)
    {
        if (_laying.Count > 0)
        {
            var from = _layFrom is { } f && IsFreeEnd(f) ? f : null;
            var to = _layingTo[^1] is { } t && IsFreeEnd(t) ? t : null;
            BeginChange();
            LayChain(source, [.. _laying], from, to, _trackType);
            EndChange();
        }

        ClearLine();
    }

    // --- Joining. ---

    /// Where a free end is, and the way leading out of the track there.
    private static ((double X, double Z) At, (double X, double Z) Out) EndOf(TrackNode node)
    {
        var segment = node.Segments[0];
        if (segment.From == node)
        {
            var d = segment.Part.StartDirection() ?? (1.0, 0.0);
            return ((node.X, node.Z), (-d.X, -d.Z));
        }

        return ((node.X, node.Z), segment.Part.EndDirection() ?? (1.0, 0.0));
    }

    /// The free end under the pointer, if one's within EndPickPixels of it on screen.
    private TrackNode? EndUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        TrackNode? best = null;
        var bestDistance = S(EndPickPixels) * S(EndPickPixels);
        foreach (var node in _visibleNodes)
        {
            if (!IsFreeEnd(node) || Project(Ground(source, (node.X, node.Z)), origin, size) is not { } at)
                continue;
            var d = at - mouse;
            var distance = d.X * d.X + d.Y * d.Y;
            if (distance < bestDistance)
                (best, bestDistance) = (node, distance);
        }

        return best;
    }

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

    /// Two arcs from one place and way to another place and way, meeting smoothly half way (equal tangent lengths); either is a straight
    /// where it would be too gentle to tell.
    private static List<Part> Biarc((double X, double Z) p1, (double X, double Z) t1, (double X, double Z) p2, (double X, double Z) t2)
    {
        var (vx, vz) = (p2.X - p1.X, p2.Z - p1.Z);
        var (tx, tz) = (t1.X + t2.X, t1.Z + t2.Z);
        var vt = vx * tx + vz * tz;
        var vv = vx * vx + vz * vz;
        var a = 2.0 * (1.0 - (t1.X * t2.X + t1.Z * t2.Z));
        double d;
        if (Math.Abs(a) < 1e-9)
        {
            var vt2 = vx * t2.X + vz * t2.Z;
            d = Math.Abs(vt2) < 1e-9 ? Math.Sqrt(vv) * 0.5 : vv / (4.0 * vt2);
        }
        else
            d = (-vt + Math.Sqrt(vt * vt + a * vv)) / a;

        var middle = ((p1.X + d * t1.X + p2.X - d * t2.X) * 0.5, (p1.Z + d * t1.Z + p2.Z - d * t2.Z) * 0.5);
        var first = ArcTo(p1, t1, middle);
        var second = ArcTo(p2, (-t2.X, -t2.Z), middle).Reversed();
        return [first, second];
    }

    /// The arc leaving a place along a way and passing through a point (or the straight to it, if it's straight ahead), any radius.
    private static Part ArcTo((double X, double Z) from, (double X, double Z) t, (double X, double Z) to)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var (nx, nz) = (-t.Z, t.X);
        var h = dx * nx + dz * nz;
        var lengthSquared = dx * dx + dz * dz;
        if (Math.Abs(h) < 1e-4 * Math.Sqrt(lengthSquared) || lengthSquared < 1e-8)
            return Part.Straight(from, to);
        var radius = lengthSquared / (2.0 * Math.Abs(h));
        var side = h >= 0 ? 1.0 : -1.0;
        var centre = (X: from.X + nx * side * radius, Z: from.Z + nz * side * radius);
        var start = Math.Atan2(from.Z - centre.Z, from.X - centre.X);
        var end = Math.Atan2(to.Z - centre.Z, to.X - centre.X);
        var turn = Math.Sign(t.X * -Math.Sin(start) + t.Z * Math.Cos(start));
        var sweep = end - start;
        if (turn >= 0)
            while (sweep <= 0) sweep += Math.Tau;
        else
            while (sweep >= 0) sweep -= Math.Tau;
        var degrees = (int)Math.Round(1746.375 / radius);
        return new Part(true, from, to, centre, radius, start, sweep, degrees);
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
            LayChain(source, [.. _laying, .. join], from, _joinEnds[0], _trackType, [.. _laying.Select(_ => false), true, false]);
            EndChange();
            ClearLine();
            _joinEnds.Clear();
            _trackMode = _modeBeforeJoin;
            return;
        }

        BeginChange();
        LayChain(source, join, _joinEnds[0], _joinEnds[1], _trackType, [true, false]);
        EndChange();
        _joinEnds.Clear();
    }

    /// A tile's column and row (the route's tiles) from the route's metres (x east, z south).
    private static (int I, int J) TileOf((double X, double Z) p) => ((int)Math.Floor(p.X / Tiles.Size), (int)Math.Floor(-p.Z / Tiles.Size));

    /// A part cut where it crosses from one tile into another: found walking along it a metre at a time, then narrowed down.
    private static List<Part> SplitAtTiles(Part part)
    {
        var length = part.Length;
        var steps = Math.Max(1, (int)Math.Ceiling(length));
        var cuts = new List<double> { 0.0 };
        var last = TileOf(part.At(0.0));
        for (var k = 1; k <= steps; k++)
        {
            var t = k / (double)steps;
            var tile = TileOf(part.At(t));
            if (tile == last)
                continue;
            var (lo, hi) = ((k - 1) / (double)steps, t);
            for (var n = 0; n < 40; n++)
            {
                var mid = (lo + hi) * 0.5;
                if (TileOf(part.At(mid)) == last)
                    lo = mid;
                else
                    hi = mid;
            }

            cuts.Add(hi);
            last = tile;
        }

        cuts.Add(1.0);
        var pieces = new List<Part>();
        for (var k = 0; k + 1 < cuts.Count; k++)
            if (cuts[k + 1] - cuts[k] > 1e-9)
                pieces.Add(part.Between(cuts[k], cuts[k + 1]));
        return pieces;
    }

    // --- Drawing. ---

    /// The track over the 3D view: the segments laid (a dot at every node), the line being laid, the part to the pointer (and, for a
    /// curve, its degrees and radius beside the pointer).
    private void DrawTrack(ImDrawListPtr draw)
    {
        if (_terrain is not { } terrain)
            return;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        var source = terrain.Source;

        var lit = new HashSet<TrackSegment>();
        foreach (var end in _joinEnds)
            lit.UnionWith(Connected(end));
        foreach (var segment in _visibleSegments)
        {
            if (_dragHidden.Contains(segment))
                continue;
            var isLit = lit.Contains(segment) || (_selectedRun?.Contains(segment) ?? false);
            DrawPart(draw, source, segment.Part, origin, size, isLit ? Rgba.White : Accent, S(isLit ? 4f : 3f));
        }

        var editing = _tool == Tool.Track && _trackPage == TrackPage.Edit;
        foreach (var node in _visibleNodes)
        {
            if ((_dragHidden.Count > 0 && node.Segments.All(_dragHidden.Contains)) || Project(Ground(source, (node.X, node.Z)), origin, size) is not { } at)
                continue;
            // (In Edit, a node not to be edited is a square with a dark edge, so it reads against the track and the ground: red at a
            // tile's edge, yellow at a joint the editor worked out.)
            if (editing && node.Made)
            {
                var half = S(4f);
                draw.AddRectFilled(at - new float2(half + 1f, half + 1f), at + new float2(half + 1f, half + 1f), Rgba.Hex(0x101114, 0.85f), S(1.5f));
                draw.AddRectFilled(at - new float2(half, half), at + new float2(half, half), node.Kind == NodeKind.TileEdge ? TileEdgeColor : JointColor, S(1f));
                continue;
            }

            draw.AddCircleFilled(at, S(2.5f), node.Segments.Any(lit.Contains) ? Rgba.White : editing ? NodeColor : Accent);
        }

        if (_tool == Tool.Track && _trackPage == TrackPage.Lay)
        {
            // (Every free end marked, to snap to or pick; the one under the pointer bigger; the ones picked to join filled.)
            var hovered = EndUnderPointer(ImGui.GetIO().MousePos, source, origin, size);
            foreach (var node in _visibleNodes)
            {
                if (!IsFreeEnd(node) || Project(Ground(source, (node.X, node.Z)), origin, size) is not { } at)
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
        }

        if (_tool == Tool.Track && _trackPage == TrackPage.Edit)
            DrawEdit(draw, source, origin, size);

        _preview = null;
        if (_layStart is not { } start)
            return;
        foreach (var part in _laying)
            DrawPart(draw, source, part, origin, size, Rgba.White, S(3f));
        if (Project(Ground(source, start), origin, size) is { } first)
            draw.AddCircleFilled(first, S(4f), Rgba.White);
        foreach (var part in _laying)
            if (Project(Ground(source, part.To), origin, size) is { } joint)
                draw.AddCircleFilled(joint, S(3.5f), Rgba.White);

        if (_pointerGround is not { } pointer || _trackMode == TrackMode.Join || Next(ToRoute(source, pointer.X, pointer.Z)) is not { } next)
            return;
        _preview = next;
        DrawPart(draw, source, next, origin, size, Rgba.White.WithAlpha(0.55f), S(2f));
        if (next.Curve && Project(Ground(source, next.To), origin, size) is { } label)
        {
            var imperial = RailWerkz.Core.Settings.Settings.Current.Units == RailWerkz.Core.Settings.UnitSystem.Imperial;
            var c = CultureInfo.InvariantCulture;
            var text = imperial ? string.Create(c, $"{next.Degrees}°  R {next.Radius / 0.3048:0} ft") : string.Create(c, $"{next.Degrees}°  R {next.Radius:0} m");
            var at = label + new float2(S(16f), -S(22f));
            Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
            Canvas.Text(draw, Mono, S(12f), at, Rgba.White, text);
        }
    }

    /// The Junctions page: a card with the junction chosen drawn as it'll be (its hand, and the angle its number or crossing makes,
    /// opened out to be seen), the five kinds as tiles in a row, its size as a row of choices (a frog number, or a diamond's angle),
    /// and Mirrored (for the two that have a hand; there, off, for the rest).
    private void DrawJunctionsPage(float width)
    {
        var list = ImGui.GetWindowDrawList();
        var handed = _junction is Junction.Turnout or Junction.Crossover;
        var mirrored = handed && _junctionMirrored;
        var name = Junctions.First(j => j.Kind == _junction).Name;
        var size = _junction == Junction.Diamond ? $"{_diamondAngle}°" : $"No. {_turnoutNumber}";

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
        JunctionPlan(list, _junction, card + new float2(S(24f), S(36f)), card + cardSize - new float2(S(24f), S(14f)), mirrored,
            _turnoutNumber, _diamondAngle, Text, S(2.5f));

        // (The kinds, as tiles.)
        Section("Type");
        var gap = S(6f);
        var tile = new float2((width - gap * (Junctions.Length - 1)) / Junctions.Length, S(62f));
        var row = ImGui.GetCursorScreenPos();
        for (var k = 0; k < Junctions.Length; k++)
        {
            var (kind, label) = Junctions[k];
            var min = row + new float2((tile.X + gap) * k, 0f);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##junction{kind}", tile))
                _junction = kind;
            var (on, hovered) = (_junction == kind, ImGui.IsItemHovered());
            list.AddRectFilled(min, min + tile, on ? Accent.WithAlpha(0.16f) : hovered ? Rgba.Hex(0xFFFFFF, 0.05f) : Rgba.Hex(0x15171B), S(6f));
            list.AddRect(min, min + tile, on ? Accent : Edge, S(6f), ImDrawFlags.None, on ? S(1.5f) : 1f);
            JunctionPlan(list, kind, min + new float2(S(9f), S(10f)), min + new float2(tile.X - S(9f), S(36f)), false, 8, 45,
                on ? Text : TextDim, S(1.75f));
            var short_ = kind == Junction.DoubleCrossover ? "Double" : label;
            var labelSize = ImGui.CalcTextSize(short_);
            list.AddText(new float2(min.X + (tile.X - labelSize.X) * 0.5f, min.Y + tile.Y - labelSize.Y - S(7f)), on ? Text : TextDim, short_);
        }

        ImGui.SetCursorScreenPos(row + new float2(0f, tile.Y));
        ImGui.Dummy(new float2(width, 0f));

        // (Its size: every choice in a row.)
        Section(_junction == Junction.Diamond ? "Angle" : "Number");
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(6f)));
        if (_junction == Junction.Diamond)
        {
            var each = new float2((width - S(4f) * (DiamondAngles.Length - 1)) / DiamondAngles.Length, 0f);
            for (var k = 0; k < DiamondAngles.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine();
                if (Segment($"{DiamondAngles[k]}°", DiamondAngles[k] == _diamondAngle, each, Accent))
                    _diamondAngle = DiamondAngles[k];
            }
        }
        else
        {
            var each = new float2((width - S(4f) * (TurnoutNumbers.Length - 1)) / TurnoutNumbers.Length, 0f);
            for (var k = 0; k < TurnoutNumbers.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine();
                if (Segment(TurnoutNumbers[k].ToString(CultureInfo.InvariantCulture), TurnoutNumbers[k] == _turnoutNumber, each, Accent))
                    _turnoutNumber = TurnoutNumbers[k];
            }
        }

        ImGui.PopStyleVar(2);

        ImGui.Dummy(new float2(0f, S(4f)));
        ImGui.BeginDisabled(!handed);
        Toggle("##mirrored", "Mirrored", ref mirrored, width);
        if (handed)
            _junctionMirrored = mirrored;
        ImGui.EndDisabled();
    }

    /// A junction drawn as a plan of its track in a box (screen pixels, so angles come out true): a turnout's straight with its branch
    /// curving off; a wye's stem splitting both ways; a crossover's two tracks and the track across (both ways for a double); a
    /// diamond's two tracks crossing at its angle. A frog number's angle is opened out (four times) to be seen; mirrored top to bottom.
    private static void JunctionPlan(ImDrawListPtr list, Junction kind, float2 min, float2 max, bool mirrored, int number, int angle, Rgba color, float thickness)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        float2 P(float x, float y) => new(min.X + x, mirrored ? max.Y - y : min.Y + y);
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
        switch (kind)
        {
            case Junction.Turnout:
            {
                var y = h * 0.85f;
                Line(0f, y, w, y);
                var (start, bend) = (w * 0.15f, w * 0.45f);
                var rise = MathF.Min((w - bend) * slope, h * 0.8f);
                Bend(start, y, bend, y, w, y - rise);
                break;
            }
            case Junction.Wye:
            {
                var y = h * 0.5f;
                var stem = w * 0.3f;
                Line(0f, y, stem, y);
                var rise = MathF.Min((w - stem) * slope * 0.5f, h * 0.48f);
                Bend(stem, y, stem + w * 0.25f, y, w, y - rise);
                Bend(stem, y, stem + w * 0.25f, y, w, y + rise);
                break;
            }
            case Junction.Crossover:
            case Junction.DoubleCrossover:
            {
                var (top, bottom) = (h * 0.15f, h * 0.85f);
                Line(0f, top, w, top);
                Line(0f, bottom, w, bottom);
                var run = MathF.Min((bottom - top) / slope, w * 0.8f);
                var (left, right) = ((w - run) * 0.5f, (w + run) * 0.5f);
                Line(left, bottom, right, top);
                if (kind == Junction.DoubleCrossover)
                    Line(left, top, right, bottom);
                break;
            }
            case Junction.Diamond:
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

    /// The route's metres (x east, z south) from the world's (metres from the terrain's origin tile), and back.
    private static (double X, double Z) ToRoute(TerrainSource source, double x, double z) =>
        (x + source.Origin.I * Tiles.Size, z - source.Origin.J * Tiles.Size);

    private static (double X, double Z) FromRoute(TerrainSource source, (double X, double Z) p) =>
        (p.X - source.Origin.I * Tiles.Size, p.Z + source.Origin.J * Tiles.Size);

    /// A place in the route's metres on the ground in the world, a little above it.
    private static (double X, double Y, double Z) Ground(TerrainSource source, (double X, double Z) p)
    {
        var (x, z) = FromRoute(source, p);
        return (x, source.HeightAt(x, z) + 0.3, z);
    }

    /// How many pieces a part's drawn (and picked) in: a few metres each near the camera, longer further off (a hundredth of the way
    /// to it), so far track costs little.
    private int Steps(TerrainSource source, Part part)
    {
        var (x, z) = FromRoute(source, part.At(0.5));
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
