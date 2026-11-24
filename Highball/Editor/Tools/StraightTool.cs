using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays straight track: click where it starts, then where it ends. Started on a track's loose end (they're marked), it carries on from
/// it: joined to it, and straight on in the way it runs.
public sealed class StraightTool : EditorTool
{
    public override string Name => "Straight";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Straight;
    public override ImGuiKey? Key => ImGuiKey._2;

    private RoutePoint? _start;
    private TrackEnd? _from;

    public override void Exit(EditorContext editor) => (_start, _from) = (null, null);

    public override bool Cancel(EditorContext editor)
    {
        if (_start is null)
            return false;
        (_start, _from) = (null, null);
        return true;
    }

    /// Where the straight ends for the pointer here: carried on from a track's end, as far along its way as the pointer's come.
    private RoutePoint? EndFor(RoutePoint? pointer)
    {
        if (pointer is not { } p || _start is not { } s)
            return pointer;
        if (_from is not { } end)
            return p;
        var (hx, hy) = (Math.Sin(end.Heading), Math.Cos(end.Heading));
        var along = Math.Max(0.0, (p.East - s.East) * hx + (p.North - s.North) * hy);
        return new RoutePoint(s.East + hx * along, s.North + hy * along);
    }

    public override void Update(EditorContext editor)
    {
        var snap = _start is null ? editor.EndUnderPointer : null;
        editor.ShowEnds(snap ?? _from);
        if (_start is { } start && EndFor(editor.Pointer) is { } end)
        {
            editor.Preview(start, end);
            var (dx, dy) = (end.East - start.East, end.North - start.North);
            editor.Label(end, string.Create(CultureInfo.InvariantCulture, $"{Math.Sqrt(dx * dx + dy * dy):0} m"));
        }

        if (!editor.PointerFree || !Keyboard.Clicked() || editor.Pointer is not { } at)
            return;

        if (_start is not { } from)
        {
            (_start, _from) = snap is { } taken ? (taken.At, (TrackEnd?)taken) : (at, null);
            return;
        }

        if (EndFor(at) is { } to && Math.Abs(to.East - from.East) + Math.Abs(to.North - from.North) > 1.0)
            editor.Submit(AddWay.Straight(editor.Route, from, to, _from));
        (_start, _from) = (null, null);
    }
}
