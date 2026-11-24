using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays straight track: click where it starts, then where it ends.
public sealed class StraightTool : EditorTool
{
    public override string Name => "Straight";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Straight;
    public override ImGuiKey? Key => ImGuiKey._2;

    private RoutePoint? _start;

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
        if (_start is { } start && editor.Pointer is { } end)
        {
            editor.Preview(start, end);
            var (dx, dy) = (end.East - start.East, end.North - start.North);
            editor.Label(end, string.Create(CultureInfo.InvariantCulture, $"{Math.Sqrt(dx * dx + dy * dy):0} m"));
        }

        if (!editor.PointerFree || !Keyboard.Clicked() || editor.Pointer is not { } at)
            return;

        if (_start is not { } from)
        {
            _start = at;
            return;
        }

        if (Math.Abs(at.East - from.East) + Math.Abs(at.North - from.North) > 1.0)
            editor.Submit(AddWay.Straight(editor.Route, from, at));
        _start = null;
    }
}
