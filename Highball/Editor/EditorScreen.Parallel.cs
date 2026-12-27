using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using static Highball.World.TrackNetwork;
using Part = Highball.World.TrackPart;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Laying beside track (the Lay page's Parallel). The first click starts it: at a free end, beside the track nearest it, as far from
/// it as the end is; or in the open, beside the track nearest the pointer, as far as a parallel turnout's set to (the Junctions
/// page's spacing), on the pointer's side.
/// Then the line follows that track to beside where the pointer is, either way along it, on through its curves (round the same
/// centres), tile edges, joints and a junction's straight on; a free end on the line (where the pointer is) finishes it there. The
/// second click lays it, as one change; Delete or Backspace lets the start go.
public sealed partial class EditorScreen
{
    /// Where a parallel line starts: the free end it starts at (if it does), where, and the place beside it on the track it follows
    /// (a segment, and how far along it).
    private (TrackNode? From, (double X, double Z) At, TrackSegment Along, double T)? _parallelStart;

    /// The line to beside the pointer this frame, how far beside the track it is, and the free end it finishes at (if it does).
    private List<Part>? _parallelLine;
    private double _parallelSpacing;
    private TrackNode? _parallelTo;

    /// How far along the track a parallel line looks for the pointer, metres.
    private const double ParallelReach = 20000.0;

    /// How near a free end has to be to the line for it to finish there, metres.
    private const double ParallelSnap = 0.05;

    /// Once a frame on the Lay page with Parallel chosen: the line to the pointer worked out; a click starts it, or lays it.
    private void ParallelInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        if (_parallelStart is { } stale && (!_world.Track.Segments.ContainsKey(stale.Along.Id) || stale.From is { } f && !TakesTrack(f)))
            _parallelStart = null;
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) && _parallelStart is not null)
        {
            _parallelStart = null;
            Sfx.Back();
        }

        (_parallelLine, _parallelTo) = (null, null);
        if (!over || _pointerGround is not { } ground)
            return;
        var p = source.ToRoute(ground.X, ground.Z);
        var end = NearestNode(io.MousePos, TakesTrack);
        if (_parallelStart is { } start)
            Follow(start, p, end);
        if (_fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;

        if (_parallelStart is not { } begun)
        {
            _parallelStart = StartParallel(end, p);
            return;
        }

        if (_parallelLine is not { Count: > 0 } line)
            return;
        BeginChange();
        LayChain(source, line, begun.From, _parallelTo, LayType(line), JunctionGeometry.Inner(line));
        EndChange();
        (_parallelStart, _parallelLine) = (null, null);
    }

    /// Where a parallel line starts: at a free end (beside the track nearest it, more than a metre off), or beside the track nearest a
    /// place, the spacing chosen out on the place's side; or null if there's no track near enough.
    private (TrackNode?, (double X, double Z), TrackSegment, double)? StartParallel(TrackNode? end, (double X, double Z) p)
    {
        var at = end is not null ? (end.X, end.Z) : p;
        TrackSegment? along = null;
        var nearest = JunctionGeometry.MaxSpacing + 0.5;
        foreach (var segment in _visibleSegments)
        {
            if (end is not null && (segment.From == end || segment.To == end) || segment.Part.ShareOf(at) is <= 0.0 or >= 1.0)
                continue;
            var off = segment.Part.DistanceTo(at);
            if (off < nearest && (end is null || off > 1.0))
                (along, nearest) = (segment, off);
        }

        if (along is null)
            return null;
        var t = along.Part.ShareOf(at);
        if (end is not null)
            return (end, at, along, t);
        var foot = along.Part.At(t);
        var left = JunctionGeometry.LeftOf(along.Part.DirectionAt(t));
        var side = (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0 ? _turnoutSpacing : -_turnoutSpacing;
        return (null, (foot.X + left.X * side, foot.Z + left.Z * side), along, t);
    }

    /// The line from where it started to beside a place (or to a free end on it): the track followed whichever way along gets nearer
    /// the place, cut there, and set beside it as far as the start is.
    private void Follow((TrackNode? From, (double X, double Z) At, TrackSegment Along, double T) start, (double X, double Z) p, TrackNode? end)
    {
        List<Part>? Line((double X, double Z) to, out double spacing)
        {
            (List<Part>? Cut, double Off, double Distance) best = (null, 0.0, double.MaxValue);
            foreach (var forward in (ReadOnlySpan<bool>)[true, false])
            {
                var path = TrackGeometry.Merged(Ahead(start.Along, start.T, forward, ParallelReach));
                if (path[0].Length < 1e-6)
                    path.RemoveAt(0);
                if (path.Count == 0)
                    continue;
                var left = JunctionGeometry.LeftOf(path[0].DirectionAt(0.0));
                var off = (start.At.X - path[0].From.X) * left.X + (start.At.Z - path[0].From.Z) * left.Z;
                for (var k = 0; k < path.Count; k++)
                {
                    var t = path[k].NearestShare(to);
                    var distance = path[k].DistanceTo(to);
                    if (distance < best.Distance)
                        best = ([.. path.Take(k), path[k].Between(0.0, t)], off, distance);
                }
            }

            spacing = Math.Abs(best.Off);
            if (best.Cut is null)
                return null;
            var line = new List<Part>();
            foreach (var part in best.Cut)
            {
                if (part.Length < 1e-3)
                    continue;
                if (part.Beside(best.Off) is not { } beside)
                    break;
                line.Add(beside);
            }

            return line.Count > 0 ? line : null;
        }

        // (A free end on the line finishes it there.)
        if (end is not null && end != start.From && Line((end.X, end.Z), out var toEnd) is { } ending &&
            Math.Abs(ending[^1].To.X - end.X) + Math.Abs(ending[^1].To.Z - end.Z) < ParallelSnap)
        {
            (_parallelLine, _parallelSpacing, _parallelTo) = (ending, toEnd, end);
            return;
        }

        _parallelLine = Line(p, out _parallelSpacing);
    }

    /// The parallel line over the 3D view: where it starts, the line to the pointer, and how far beside the track it is.
    private void DrawParallel(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_parallelStart is not { } start)
            return;
        if (Project(Ground(source, start.At), origin, size) is { } first)
            draw.AddCircleFilled(first, S(4f), Rgba.White);
        if (_parallelLine is not { } line)
            return;
        foreach (var part in line)
            DrawPart(draw, source, part, origin, size, Rgba.White.WithAlpha(0.55f), S(2f));
        if (Project(Ground(source, line[^1].To), origin, size) is { } label)
        {
            var text = Units.Length(_parallelSpacing);
            var at = label + new float2(S(16f), -S(22f));
            Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
            Canvas.Text(draw, Mono, S(12f), at, Rgba.White, text);
        }
    }
}
