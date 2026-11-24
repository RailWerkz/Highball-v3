using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Track;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays a siding beside a track (as v2's Siding tool): click a track where the first switch's points go, and the pointer shows the
/// siding leaving through a turnout, easing over to the spacing and running beside the track, following it, to level with the
/// pointer; click again for its end. Passing: a second turnout back into the track. Stub: a plain end. F flips the side.
public sealed class SidingTool : EditorTool
{
    public override string Name => "Siding";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Siding;
    public override ImGuiKey? Key => ImGuiKey._5;

    public bool Stub;
    public int Size = 10;
    public bool Right = true;

    /// How far the siding runs from the track, metres (the Track window's slider).
    public float Spacing = 4.5f;
    public const float MinSpacing = 3.5f;
    public const float MaxSpacing = 25f;
    private const double Step = 2.0;
    /// The least parallel track a passing siding has between its leads, and a stub past its lead.
    private const double LeastParallel = 10.0;
    /// How much track the line keeps behind the first switch, and past the second.
    private const double ShortestStub = 6.0;
    private const double EndClear = 3.0;

    /// The line the siding leaves, and how far along it the first switch's points are.
    private (TrackPlace.Line Line, double S)? _start;

    public override void Exit(EditorContext editor) => _start = null;

    public override bool Cancel(EditorContext editor)
    {
        if (_start is null)
            return false;
        _start = null;
        return true;
    }

    public override void Update(EditorContext editor)
    {
        if (editor.KeysFree && ImGui.IsKeyPressed(ImGuiKey.F, false))
            Right = !Right;
        // (The line it started on, changed or gone meanwhile: let go.)
        if (_start is { } held && editor.Route.FindWay(held.Line.Way.Id) != held.Line.Way)
            _start = null;
        if (!editor.PointerFree || editor.Pointer is not { } pointer)
            return;

        if (_start is not { } start)
        {
            if (TrackPlace.Near(editor, pointer, Math.Max(4f, editor.MetresPerPixel * 12f)) is not { } on)
                return;
            editor.Label(on.At, "Siding starts here");
            if (Keyboard.Clicked())
            {
                var line = TrackPlace.Of(editor.Route, on.Way);
                _start = (line, line.S(on));
            }

            return;
        }

        var plan = Plan(start.Line, start.S, pointer);
        if (plan.Path.Count >= 2)
            editor.Path(plan.Path);
        editor.Label(plan.Path.Count > 0 ? plan.Path[^1] : pointer, plan.Problem ?? string.Create(CultureInfo.InvariantCulture,
            $"{(Stub ? "Stub" : "Passing")} No. {Size}   {plan.Length:0} m"));

        if (!Keyboard.Clicked())
            return;
        if (plan.Problem is { } problem)
        {
            editor.Notice(problem);
            return;
        }

        if (editor.Submit(Lay(editor.Route, start.Line, start.S, plan)))
            _start = null;
    }

    private sealed record SidingPlan(List<RoutePoint> Path, double End, double Length, string? Problem);

    /// The siding from s0 along the line towards the pointer: its points, how far along the line it ends, and why it can't be laid.
    private SidingPlan Plan(TrackPlace.Line line, double s0, RoutePoint pointer)
    {
        // How far along the line the pointer's level with, and which way that is from the points.
        var (best, bestDistance) = (s0, double.MaxValue);
        for (var s = 0.0; s <= line.Length; s += 1.0)
        {
            var at = line.At(s).At;
            var d = Math.Pow(at.East - pointer.East, 2) + Math.Pow(at.North - pointer.North, 2);
            if (d < bestDistance)
                (best, bestDistance) = (s, d);
        }

        var dir = best >= s0 ? 1.0 : -1.0;
        var length = Math.Abs(best - s0);
        var lead = SidingLead.Length(Size, Spacing);
        var side = Right ? 1.0 : -1.0;

        var path = new List<RoutePoint>();
        var steps = Math.Max(1, (int)Math.Ceiling(length / Step));
        for (var k = 0; k <= steps; k++)
        {
            var x = length * k / steps;
            var off = SidingLead.Offset(Size, Spacing, x);
            if (!Stub)
                off = Math.Min(off, SidingLead.Offset(Size, Spacing, length - x));
            var (at, e, n) = line.At(s0 + dir * x);
            // Right of the way the siding runs.
            var (re, rn) = (n * dir, -e * dir);
            path.Add(new RoutePoint(at.East + re * off * side, at.North + rn * off * side));
        }

        var behind = dir > 0 ? s0 : line.Length - s0;
        var ahead = dir > 0 ? line.Length - best : best;
        var problem = length < (Stub ? lead : 2.0 * lead) + LeastParallel ? "Too short for a siding"
            : behind < ShortestStub || (!Stub && ahead < EndClear) ? "Too near the end of the track"
            : null;
        return new SidingPlan(path, best, length, problem);
    }

    /// The edit: the line with the switch points put in, the siding from the first (to the second, passing), and the switches sized.
    private SetTrack Lay(RouteState route, TrackPlace.Line line, double s0, SidingPlan plan)
    {
        var next = route.Info.NextId;
        var (through, at) = TrackPlace.Insert(route, line, Stub ? [s0] : [s0, plan.End], ref next);
        var siding = TrackPlace.Through(route, plan.Path, at[0], Stub ? null : at[1], ref next);
        (long, int)[] sizes = Stub ? [(at[0].Node, Size)] : [(at[0].Node, Size), (at[1].Node, Size)];
        return new SetTrack([through, siding], [], sizes);
    }
}
