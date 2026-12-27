using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A panel at the left of the screen in a game, under the menu bar: the Extra Board, Track warrants, Horn & bell and Save & Load. It
/// slides in from the left edge and out again, as tall as what's in it (its lists shorter where there isn't the room, then scrolled),
/// one of them at a time: the one opened last, any other put away.
public sealed class LeftPanel
{
    private const float Wide = SidePanel.Wide, Margin = SidePanel.Margin;
    private static LeftPanel? _newest;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
    private float _slid, _tall = 500f, _less;
    private bool _was;

    /// Moved on for this frame; put away (shown), once another's been opened since. Whether any of it's in sight.
    public bool Update(ref bool shown)
    {
        if (shown && !_was)
            _newest = this;
        else if (shown && _newest != this)
            shown = false;
        _was = shown;
        _slid = _slide.Update(shown);
        return _slide.Seen;
    }

    /// Drawn from top, no farther down than bottom: its head (its name, and what it's about), and what's in it under that. Whether its
    /// cross was clicked.
    public bool Draw(string id, float2 size, float top, float bottom, bool showing, string name, string about, Action<Column> inside)
    {
        const float Head = 76f;
        var k = MathF.Min(S(1f), size.X / 1920f);
        var rim = Casing.Rim(k);
        var room = MathF.Max((bottom - top - rim * 2f) / k, 300f);
        var closed = false;
        var min = new float2(MathF.Round(-(Wide * k + rim * 2f) * (1f - _slid)), MathF.Round(top));
        var box = new float2(Wide, MathF.Min(_tall - _less, room)) * k;
        DriveHud.Panel(id, min, box + new float2(rim, rim) * 2f, _slide.Home && showing, (draw, at) =>
        {
            var (from, to) = (at + new float2(Margin, Margin) * k, at + new float2(Wide - Margin, Head) * k);
            Bevel(draw, from, to, Well, true);
            var type = 26f * k * HeadingScale;
            var (tall, small) = (Canvas.TextSize(PlateFont, type, name).Y, about.Length > 0 ? Canvas.TextSize(WordFont, 14f * k, about).Y + 2f * k : 0f);
            var y = (from.Y + to.Y - tall - small) * 0.5f;
            draw.AddText(PlateFont, type, new float2(from.X + 18f * k, y), Text, name);
            Instruments.Clipped(draw, WordFont, 14f * k, new float2(from.X + 18f * k, y + tall + 2f * k), to.X - 12f * k, TextDim, about);
            closed = SidePanel.Cross(draw, new float2(to.X, from.Y), k);

            ImGui.SetCursorScreenPos(at + new float2(k, (Head + 1f) * k));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
            ImGui.PushFont(WordFont, 14f * k);
            if (ImGui.BeginChild($"{id}page", new float2(box.X - 2f * k, MathF.Max(box.Y - (Head + 2f) * k, 1f))))
            {
                var start = new float2(at.X + Margin * k, ImGui.GetCursorScreenPos().Y + 7f * k);
                var page = new Column(ImGui.GetWindowDrawList(), start, (Wide - Margin * 2f) * k, k) { Less = _less };
                inside(page);
                // (How tall it'd be with its lists in full, and so how much they've to give up next time.)
                _tall = Head + 1f + 7f + (page.Y - start.Y) / k + page.Given + 9f;
                _less = MathF.Max(_tall - room, 0f);
                if (_less > 0f)
                    _less = MathF.Ceiling(_less);
                ImGui.SetCursorScreenPos(new float2(start.X, page.Y + 6f * k));
                ImGui.Dummy(new float2(1f, 1f));
            }

            ImGui.EndChild();
            ImGui.PopFont();
            ImGui.PopStyleVar();
        }, rim);
        return closed && showing;
    }
}
