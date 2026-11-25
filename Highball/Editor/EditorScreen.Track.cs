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
/// point off. Join waits until no line's being laid. The free ends of the lines laid are marked as Join marks them, and the pointer
/// snaps to them: a line started or finished at one is made one with that line when it's finished.
///
/// Joining: every free end of the lines laid is marked (a ring and a dot); click one, then another, and the two lines are lit and the
/// join between them shown: two arcs meeting smoothly, leaving the first end and arriving at the second along the way each line goes
/// there (a biarc). Enter lays it, making the two lines one (or a line joined to its own other end a loop); Backspace takes the ends
/// off, the second first; Delete lets both go.
///
/// A finished line's split at every tile edge it crosses, so no piece is longer than a tile's diagonal and every piece is in one tile
/// (and so one region): an edit only ever touches the pieces of the tiles it's in. Held here for now, drawn over the view.
public sealed partial class EditorScreen
{
    private enum TrackMode { Straight, Curve, Join }
    private TrackMode _trackMode = TrackMode.Straight;

    /// A part of a line: a straight from From to To, or a curve round Centre at Radius from angle Start turning Sweep (radians, the
    /// angle of x east, z south from the centre; signed the way it turns), Degrees of curvature. World metres, x east, z south.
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
    }

    /// The line being laid: where it started, and its parts so far; the end of a line laid before it started from, if it did, and
    /// for each part, the end of a line it finished at, if it did (finished, the line's made one with those).
    private (double X, double Z)? _layStart;
    private readonly List<Part> _laying = [];
    private (Line Line, bool AtStart)? _layFrom;
    private readonly List<(Line Line, bool AtStart)?> _layingTo = [];

    /// A line laid: its pieces in order, each in one tile; closed when it's been joined round to itself (it has no ends).
    private sealed class Line
    {
        public List<Part> Pieces = [];
        public bool Closed;
    }

    /// The lines finished.
    private readonly List<Line> _laid = [];

    /// The ends picked to join, in the order picked: a line, and whether it's its start (not its end).
    private readonly List<(Line Line, bool AtStart)> _joinEnds = [];

    /// How near the pointer has to be to a line's end on screen to pick it, pixels.
    private const float EndPickPixels = 16f;

    /// Where the pointer is on the ground (snapped to a guide, if it is), in 3D.
    private (double X, double Y, double Z)? _pointerGround;

    /// Radius in metres of a curve of so many degrees (arc definition: 5729.58 ft over the degrees).
    private static double RadiusOf(int degrees) => 1746.375 / degrees;

    private const int MinDegrees = 1, MaxDegrees = 12;

    private bool Laying => _layStart is not null;

    /// The Track window: Straight, Curve and Join across the top, in thirds (Join not while a line's being laid).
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
        if (Segment("Straight", _trackMode == TrackMode.Straight, third, Accent))
            _trackMode = TrackMode.Straight;
        ImGui.SameLine();
        if (Segment("Curve", _trackMode == TrackMode.Curve, third, Accent))
            _trackMode = TrackMode.Curve;
        ImGui.SameLine();
        ImGui.BeginDisabled(Laying);
        if (Segment("Join", _trackMode == TrackMode.Join, third, Accent))
            _trackMode = TrackMode.Join;
        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// Once a frame in 3D with the Track tool: a click (over the viewport, not looking round) starts or adds to the line, Enter finishes
    /// it, Delete throws it away.
    private void TrackInput(bool over)
    {
        var io = ImGui.GetIO();
        if (_tool != Tool.Track || !_world3D)
            return;
        if (_trackMode == TrackMode.Join)
        {
            JoinInput(over);
            return;
        }

        _joinEnds.Clear();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
            FinishLine();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            ClearLine();

        // (Backspace takes the last point off: the last part, or with none, the start.)
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && Laying)
        {
            if (_laying.Count > 0)
            {
                _laying.RemoveAt(_laying.Count - 1);
                _layingTo.RemoveAt(_layingTo.Count - 1);
            }
            else
                ClearLine();
        }

        // (Near a free end of a line laid before, the pointer's on it, as Join marks them, over any guide.)
        (Line Line, bool AtStart)? end = null;
        if (over && _terrain is { } terrain)
        {
            var (min, max) = _viewport;
            end = EndUnderPointer(io.MousePos, terrain.Source, min, max - min);
            if (end is { } e)
            {
                var place = EndOf(e.Line, e.AtStart).At;
                _pointerGround = (place.X, terrain.Source.HeightAt(place.X, place.Z), place.Z);
                _snapAt = Project(Ground(terrain.Source, place), min, max - min);
            }
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;

        var at = (ground.X, ground.Z);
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

    private void ClearLine()
    {
        (_layStart, _layFrom) = (null, null);
        _laying.Clear();
        _layingTo.Clear();
    }

    /// Joining: a click on a line's free end picks it (two at most, not the same end twice), Enter lays the join, Backspace takes the
    /// last end picked off, Delete both.
    private void JoinInput(bool over)
    {
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
            AcceptJoin();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            _joinEnds.Clear();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _joinEnds.Count > 0)
            _joinEnds.RemoveAt(_joinEnds.Count - 1);
        // (Ends of lines that are gone, or closed round, since they were picked aren't kept.)
        _joinEnds.RemoveAll(e => !_laid.Contains(e.Line) || e.Line.Closed);

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _joinEnds.Count >= 2 || _terrain is not { } terrain)
            return;
        var (min, max) = _viewport;
        if (EndUnderPointer(io.MousePos, terrain.Source, min, max - min) is { } end && !_joinEnds.Contains(end))
            _joinEnds.Add(end);
    }

    /// Where the line's got to, and the way it's going there (none until its first part).
    private ((double X, double Z) At, (double X, double Z)? Direction) LineEnd() =>
        _laying.Count > 0 ? (_laying[^1].To, _laying[^1].EndDirection())
        : (_layStart!.Value, _layFrom is { } from ? EndOf(from.Line, from.AtStart).Out : null);

    /// The next part to the pointer: a straight, or (choosing Curve, once the line has a way it's going) a curve.
    private Part? Next((double X, double Z) to)
    {
        var (from, direction) = LineEnd();
        if ((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z) < 0.25)
            return null;
        if (_trackMode != TrackMode.Curve || direction is not { } t)
            return Part.Straight(from, to);
        return CurveTo(from, t, to);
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

    /// The line laid so far, finished: split at the tile edges it crosses and kept; then laying starts afresh.
    private void FinishLine()
    {
        if (_laying.Count == 0)
        {
            ClearLine();
            return;
        }

        // (Made one with the line it started from, run up to the end it left, and the line it finished at, run on from there.)
        var pieces = _laying.SelectMany(SplitAtTiles).ToList();
        var (from, to) = (_layFrom, _layingTo[^1]);
        if (from is { } f && !_laid.Contains(f.Line))
            from = null;
        if (to is { } t && !_laid.Contains(t.Line))
            to = null;
        if (from is { } a)
        {
            var before = a.AtStart ? Enumerable.Reverse(a.Line.Pieces).Select(p => p.Reversed()).ToList() : a.Line.Pieces;
            a.Line.Pieces = [.. before, .. pieces];
            if (to is { } b && b.Line == a.Line)
                a.Line.Closed = true;
            else if (to is { } c)
            {
                a.Line.Pieces.AddRange(c.AtStart ? c.Line.Pieces : Enumerable.Reverse(c.Line.Pieces).Select(p => p.Reversed()));
                _laid.Remove(c.Line);
            }
        }
        else if (to is { } c)
        {
            c.Line.Pieces = [.. pieces, .. (c.AtStart ? c.Line.Pieces : Enumerable.Reverse(c.Line.Pieces).Select(p => p.Reversed()))];
        }
        else
            _laid.Add(new Line { Pieces = pieces });

        ClearLine();
    }

    // --- Joining. ---

    /// Where a line's end is, and the way leading out of the line there.
    private static ((double X, double Z) At, (double X, double Z) Out) EndOf(Line line, bool atStart)
    {
        if (atStart)
        {
            var first = line.Pieces[0];
            var d = first.StartDirection() ?? (1.0, 0.0);
            return (first.From, (-d.X, -d.Z));
        }

        var last = line.Pieces[^1];
        return (last.To, last.EndDirection() ?? (1.0, 0.0));
    }

    /// The free end of a line under the pointer, if one's within EndPickPixels of it on screen.
    private (Line Line, bool AtStart)? EndUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        (Line, bool)? best = null;
        var bestDistance = S(EndPickPixels) * S(EndPickPixels);
        foreach (var line in _laid)
        {
            if (line.Closed)
                continue;
            foreach (var atStart in (ReadOnlySpan<bool>)[true, false])
            {
                if (Project(Ground(source, EndOf(line, atStart).At), origin, size) is not { } at)
                    continue;
                var d = at - mouse;
                var distance = d.X * d.X + d.Y * d.Y;
                if (distance < bestDistance)
                    (best, bestDistance) = ((line, atStart), distance);
            }
        }

        return best;
    }

    /// The join between the two ends picked: leaving the first along the way out of its line, arriving at the second along the way
    /// into its line.
    private List<Part>? JoinParts()
    {
        if (_joinEnds.Count < 2)
            return null;
        var (p1, t1) = EndOf(_joinEnds[0].Line, _joinEnds[0].AtStart);
        var (p2, out2) = EndOf(_joinEnds[1].Line, _joinEnds[1].AtStart);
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

    /// The join laid: the two lines and it made one (the first line's end, the join, the second line's), or a line joined to its own
    /// other end closed round.
    private void AcceptJoin()
    {
        if (JoinParts() is not { } join)
            return;
        var ((a, aStart), (b, bStart)) = (_joinEnds[0], _joinEnds[1]);
        var joinPieces = join.SelectMany(SplitAtTiles).ToList();
        if (a == b)
        {
            // (Round to its own other end: from its end, the join, back to its start, so it runs one way all round.)
            if (aStart)
                joinPieces = [.. Enumerable.Reverse(joinPieces).Select(p => p.Reversed())];
            a.Pieces.AddRange(joinPieces);
            a.Closed = true;
        }
        else
        {
            // (The first line made to run up to its end picked, then the join, then the second line run on from its end picked.)
            var first = aStart ? Enumerable.Reverse(a.Pieces).Select(p => p.Reversed()).ToList() : a.Pieces;
            var second = bStart ? b.Pieces : Enumerable.Reverse(b.Pieces).Select(p => p.Reversed()).ToList();
            a.Pieces = [.. first, .. joinPieces, .. second];
            _laid.Remove(b);
        }

        _joinEnds.Clear();
    }

    /// A tile's column and row in the world's metres (x east, z south from the origin tile's south-west corner).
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

    /// The lines over the 3D view: the pieces laid (each split marked), the line being laid, the part to the pointer (and, for a curve,
    /// its degrees and radius beside the pointer).
    private void DrawTrack(ImDrawListPtr draw)
    {
        if (_terrain is not { } terrain)
            return;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        var source = terrain.Source;

        var picked = _joinEnds.Select(e => e.Line).ToHashSet();
        foreach (var line in _laid)
        {
            var lit = picked.Contains(line);
            foreach (var piece in line.Pieces)
                DrawPart(draw, source, piece, origin, size, lit ? Rgba.White : Accent, S(lit ? 4f : 3f));
            foreach (var piece in line.Pieces)
                foreach (var end in (ReadOnlySpan<(double X, double Z)>)[piece.From, piece.To])
                    if (Project(Ground(source, end), origin, size) is { } at)
                        draw.AddCircleFilled(at, S(2.5f), lit ? Rgba.White : Accent);
        }

        if (_tool == Tool.Track)
        {
            // (Every free end marked, to snap to or pick; the one under the pointer bigger; the ones picked to join filled.)
            var hovered = EndUnderPointer(ImGui.GetIO().MousePos, source, origin, size);
            foreach (var line in _laid.Where(l => !l.Closed))
                foreach (var atStart in (ReadOnlySpan<bool>)[true, false])
                {
                    if (Project(Ground(source, EndOf(line, atStart).At), origin, size) is not { } at)
                        continue;
                    var isPicked = _joinEnds.Contains((line, atStart));
                    var isHovered = hovered == (line, atStart);
                    var ring = S(isHovered ? 11f : 9f);
                    if (isPicked)
                        draw.AddCircleFilled(at, ring, Accent.WithAlpha(0.35f));
                    draw.AddCircle(at, ring, Rgba.White, 0, S(2f));
                    draw.AddCircleFilled(at, S(4f), Accent);
                }

            if (_trackMode == TrackMode.Join && JoinParts() is { } join)
                foreach (var part in join)
                    DrawPart(draw, source, part, origin, size, Rgba.Hex(0xB4B6BA, 0.85f), S(3f));
        }

        if (_layStart is not { } start)
            return;
        foreach (var part in _laying)
            DrawPart(draw, source, part, origin, size, Rgba.White, S(3f));
        if (Project(Ground(source, start), origin, size) is { } first)
            draw.AddCircleFilled(first, S(4f), Rgba.White);
        foreach (var part in _laying)
            if (Project(Ground(source, part.To), origin, size) is { } joint)
                draw.AddCircleFilled(joint, S(3.5f), Rgba.White);

        if (_pointerGround is not { } pointer || _trackMode == TrackMode.Join || Next((pointer.X, pointer.Z)) is not { } next)
            return;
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

    /// A place on the ground, a little above it.
    private static (double X, double Y, double Z) Ground(TerrainSource source, (double X, double Z) p) => (p.X, source.HeightAt(p.X, p.Z) + 0.3, p.Z);

    /// A part drawn on the ground in pieces of a few metres, so it lies over the hills between its ends.
    private void DrawPart(ImDrawListPtr draw, TerrainSource source, Part part, float2 origin, float2 size, Rgba color, float thickness)
    {
        var steps = Math.Clamp((int)Math.Ceiling(part.Length / 4.0), 1, 2000);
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
