using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The line data's marks moved (the Lines window open, 3D): a click on a mark's dot selects it; its arrow along the track (or the dot)
/// dragged slides it along the track, round curves and straight on through junctions; let go, the change made as one step to undo. A
/// industry or yard track's end, or a door, that would no longer be on its other end's track is put back.
public sealed partial class EditorScreen
{
    private enum MarkKind { Range, Anchor, Location, Dark, Detector, Spot, Door, YardTrack }

    /// A mark: what it's of (its id), and which of its points (0: its first end, 1: its second; a door: its index).
    private readonly record struct LineMark(MarkKind Kind, int Id, int End);

    private LineMark? _markPicked;

    /// The mark being dragged: where it was, where it's been dragged to, the track it was on and where along it, and where along the
    /// track the drag was taken.
    private bool _markDragging;
    private (double X, double Z) _markFrom, _markTo;
    private (TrackSegment Segment, double T, (double X, double Z) Way)? _markTrack;
    private double _markGrab;

    /// The marks shown (on the line shown), each with where it is.
    private IEnumerable<(LineMark Mark, (double X, double Z) At)> MarksShown()
    {
        var data = Lines;
        foreach (var r in data.Ranges.Where(r => OnLine(r.Line)))
        {
            yield return (new(MarkKind.Range, r.Id, 0), r.From);
            yield return (new(MarkKind.Range, r.Id, 1), r.To);
        }

        foreach (var a in data.Anchors.Where(a => OnLine(a.Line)))
            yield return (new(MarkKind.Anchor, a.Id, 0), (a.X, a.Z));
        foreach (var l in data.Locations.Where(l => OnLine(l.Line)))
            yield return (new(MarkKind.Location, l.Id, 0), l.At);

        foreach (var d in data.Dark.Where(d => OnLine(d.Line)))
        {
            yield return (new(MarkKind.Dark, d.Id, 0), d.From);
            yield return (new(MarkKind.Dark, d.Id, 1), d.To);
        }

        foreach (var d in data.Detectors.Where(d => OnLine(d.Line)))
            yield return (new(MarkKind.Detector, d.Id, 0), (d.X, d.Z));
        foreach (var s in data.IndustryTracks.Where(s => OnLine(s.Line)))
        {
            yield return (new(MarkKind.Spot, s.Id, 0), s.From);
            yield return (new(MarkKind.Spot, s.Id, 1), s.To);
            for (var k = 0; k < s.Doors.Length; k++)
                yield return (new(MarkKind.Door, s.Id, k), s.Doors[k]);
        }

        foreach (var t in data.YardTracks.Where(t => OnLine(t.Line)))
        {
            yield return (new(MarkKind.YardTrack, t.Id, 0), t.From);
            yield return (new(MarkKind.YardTrack, t.Id, 1), t.To);
        }
    }

    /// Where a mark is now (none: it's gone).
    private (double X, double Z)? PointOf(LineMark m)
    {
        var data = Lines;
        return m.Kind switch
        {
            MarkKind.Range => data.Ranges.Find(x => x.Id == m.Id) is { } r ? m.End == 0 ? r.From : r.To : null,
            MarkKind.Anchor => data.Anchors.Find(x => x.Id == m.Id) is { } a ? (a.X, a.Z) : null,
            MarkKind.Location => data.Locations.Find(x => x.Id == m.Id) is { } l ? l.At : null,
            MarkKind.Dark => data.Dark.Find(x => x.Id == m.Id) is { } d ? m.End == 0 ? d.From : d.To : null,
            MarkKind.Detector => data.Detectors.Find(x => x.Id == m.Id) is { } d ? (d.X, d.Z) : null,
            MarkKind.Spot => data.IndustryTracks.Find(x => x.Id == m.Id) is { } s ? m.End == 0 ? s.From : s.To : null,
            MarkKind.Door => data.IndustryTracks.Find(x => x.Id == m.Id) is { } s && m.End < s.Doors.Length ? s.Doors[m.End] : null,
            MarkKind.YardTrack => data.YardTracks.Find(x => x.Id == m.Id) is { } t ? m.End == 0 ? t.From : t.To : null,
            _ => null,
        };
    }

    /// The other end a mark must stay on one track with (an industry or yard track's other end; a door's track's first end), if it has one.
    private (double X, double Z)? TiedTo(LineMark m)
    {
        var data = Lines;
        return m.Kind switch
        {
            MarkKind.Spot => data.IndustryTracks.Find(x => x.Id == m.Id) is { } s ? m.End == 0 ? s.To : s.From : null,
            MarkKind.Door => data.IndustryTracks.Find(x => x.Id == m.Id) is { } s ? s.From : null,
            MarkKind.YardTrack => data.YardTracks.Find(x => x.Id == m.Id) is { } t ? m.End == 0 ? t.To : t.From : null,
            _ => null,
        };
    }

    /// A mark moved to a place, in the line data given.
    private static void MoveMark(LineData d, LineMark m, (double X, double Z) p)
    {
        switch (m.Kind)
        {
            case MarkKind.Range when d.Ranges.Find(x => x.Id == m.Id) is { } r:
                Replace(d.Ranges, r, m.End == 0 ? r with { From = p } : r with { To = p });
                break;
            case MarkKind.Anchor when d.Anchors.Find(x => x.Id == m.Id) is { } a:
                Replace(d.Anchors, a, a with { X = p.X, Z = p.Z });
                break;
            case MarkKind.Location when d.Locations.Find(x => x.Id == m.Id) is { } l:
                Replace(d.Locations, l, l with { At = p });
                break;
            case MarkKind.Dark when d.Dark.Find(x => x.Id == m.Id) is { } k:
                Replace(d.Dark, k, m.End == 0 ? k with { From = p } : k with { To = p });
                break;
            case MarkKind.Detector when d.Detectors.Find(x => x.Id == m.Id) is { } t:
                Replace(d.Detectors, t, t with { X = p.X, Z = p.Z });
                break;
            case MarkKind.Spot when d.IndustryTracks.Find(x => x.Id == m.Id) is { } s:
                Replace(d.IndustryTracks, s, m.End == 0 ? s with { From = p } : s with { To = p });
                break;
            case MarkKind.Door when d.IndustryTracks.Find(x => x.Id == m.Id) is { } s && m.End < s.Doors.Length:
                Replace(d.IndustryTracks, s, s with { Doors = [.. s.Doors.Select((v, i) => i == m.End ? p : v)] });
                break;
            case MarkKind.YardTrack when d.YardTracks.Find(x => x.Id == m.Id) is { } y:
                Replace(d.YardTracks, y, m.End == 0 ? y with { From = p } : y with { To = p });
                break;
        }
    }

    /// The track under a place: its segment, how far along it, the way it goes there.
    private (TrackSegment Segment, double T, (double X, double Z) Way)? TrackAt((double X, double Z) p)
    {
        if (_world.Track.SegmentsNear(p, 3.0).MinBy(s => s.Part.DistanceTo(p)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(p);
        return (segment, t, segment.Part.DirectionAt(t));
    }

    /// The picked mark's arrow on screen, along the track: from the dot to its tip.
    private (float2 Middle, float2 Tip)? MarkArrow((double X, double Z) at, TerrainSource source, float2 origin, float2 size) =>
        TrackAt(at) is { } track && Gizmo(source, at, track.Way, origin, size) is { } g ? (g.Middle, g.Forward) : null;

    /// Once a frame in 3D, before the tools: a drag carried on (let go, the change made), or a click on the picked mark's arrow or dot
    /// taking it, or on a mark selecting it. Whether it had the pointer.
    private bool LineMarksInput(bool over)
    {
        if (!_showLines || !_world3D || _linePick != LinePick.None || _world.Terrain is not { } terrain)
        {
            (_markPicked, _markDragging) = (null, false);
            return false;
        }

        var io = ImGui.GetIO();
        var source = terrain.Source;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        var mouse = io.MousePos;
        if (_markDragging && _markPicked is { } dragged)
        {
            if (_markTrack is { } track && Pick(mouse, origin, size, source) is { } ground)
            {
                var p = source.ToRoute(ground.X, ground.Z);
                var along = (p.X - _markFrom.X) * track.Way.X + (p.Z - _markFrom.Z) * track.Way.Z - _markGrab;
                if (TrackNetwork.Along(track.Segment, track.T, along >= 0.0, Math.Abs(along)) is { } place)
                    _markTo = place.At;
            }

            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            _markDragging = false;
            var to = _markTo;
            if (to == _markFrom)
                return true;
            if (TiedTo(dragged) is { } tied && TrackStretches.Between(_world.Track, tied, to) is null)
            {
                Say("Not moved: its ends must be on one track", RailWerkz.Core.Logging.Log.Level.Warn);
                return true;
            }

            ChangeLines(d => MoveMark(d, dragged, to));
            return true;
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            _markPicked = null;
        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;

        // (The picked mark's arrow or dot: its drag taken.)
        if (_markPicked is { } picked && PointOf(picked) is { } at && TrackAt(at) is { } under
            && Project(Ground(source, at), origin, size) is { } dot)
        {
            var onArrow = MarkArrow(at, source, origin, size) is { } arrow && DistanceToLine(mouse, arrow.Middle, arrow.Tip) <= S(GizmoPickPixels);
            if ((onArrow || Distance(dot, mouse) <= S(MarkPickPixels)) && Pick(mouse, origin, size, source) is { } grabbed)
            {
                var g = source.ToRoute(grabbed.X, grabbed.Z);
                (_markDragging, _markFrom, _markTo, _markTrack) = (true, at, at, under);
                _markGrab = (g.X - at.X) * under.Way.X + (g.Z - at.Z) * under.Way.Z;
                return true;
            }
        }

        // (A mark's dot: it selected; anywhere else, the one picked let go.)
        var (best, nearest) = ((LineMark?)null, S(MarkPickPixels));
        foreach (var (mark, p) in MarksShown())
            if (Project(Ground(source, p), origin, size) is { } q && Distance(q, mouse) is var d && d < nearest)
                (best, nearest) = (mark, d);
        _markPicked = best;
        return best is not null;
    }

    /// How near the pointer must be to a mark's dot to take it (pixels).
    private const float MarkPickPixels = 9f;

    /// Where a point of the marks is drawn: the one being dragged where it's been dragged to.
    private (double X, double Z) Shown((double X, double Z) p) => _markDragging && p == _markFrom ? _markTo : p;

    /// The picked mark: a ring round its dot, and its arrow along the track (lit under the pointer or dragged).
    private void DrawPickedMark(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_markPicked is not { } picked || PointOf(picked) is not { } point)
            return;
        var at = Shown(point);
        if (Project(Ground(source, at), origin, size) is not { } dot)
            return;
        draw.AddCircle(dot, S(9f), Accent, 0, S(2f));
        if (MarkArrow(at, source, origin, size) is { } arrow)
            Arrow(draw, arrow.Middle, arrow.Tip, ForwardColor,
                _markDragging || DistanceToLine(ImGui.GetIO().MousePos, arrow.Middle, arrow.Tip) <= S(GizmoPickPixels));
    }
}
