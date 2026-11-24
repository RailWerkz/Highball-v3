using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays straight track: click where it starts, then where it ends, and on from there piece by piece (Curve carries on from it too).
/// Started on a track's loose end (they're marked), it carries on from it: joined to it, and straight on in the way it runs.
/// Backspace stops.
public sealed class StraightTool : EditorTool
{
    public override string Name => "Straight";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Straight;
    public override ImGuiKey? Key => ImGuiKey._2;

    public override bool Cancel(EditorContext editor)
    {
        if (Laying.Current.Start is null)
            return false;
        Laying.Current.Clear();
        return true;
    }

    /// Where the straight ends for the pointer here: on in the way the track runs, as far along as the pointer's come.
    private static RoutePoint? EndFor(RoutePoint? pointer)
    {
        var lay = Laying.Current;
        if (pointer is not { } p || lay.Start is not { } s || lay.Heading is not { } h)
            return pointer;
        var (hx, hy) = (Math.Sin(h), Math.Cos(h));
        var along = Math.Max(0.0, (p.East - s.East) * hx + (p.North - s.North) * hy);
        return new RoutePoint(s.East + hx * along, s.North + hy * along);
    }

    public override void Update(EditorContext editor)
    {
        var lay = Laying.Current;
        lay.Forget(editor.Route);
        var snap = lay.Start is null ? editor.EndUnderPointer : null;
        editor.ShowEnds(snap ?? lay.From);
        if (lay.Start is { } start && EndFor(editor.Pointer) is { } end)
        {
            editor.Preview(start, end);
            var (dx, dy) = (end.East - start.East, end.North - start.North);
            editor.Label(end, string.Create(CultureInfo.InvariantCulture, $"{Math.Sqrt(dx * dx + dy * dy):0} m"));
        }

        if (!editor.PointerFree || !Keyboard.Clicked() || editor.Pointer is not { } at)
            return;

        if (lay.Start is not { } from)
        {
            lay.Begin(at, snap);
            return;
        }

        if (EndFor(at) is { } to && Math.Abs(to.East - from.East) + Math.Abs(to.North - from.North) > 1.0)
        {
            RoutePoint[] points = [from, to];
            var add = AddWay.Through(editor.Route, points, lay.From, null);
            if (editor.Submit(add))
                lay.Carry(add.Way, points);
        }
    }
}
