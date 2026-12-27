using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A window in the middle of the screen: the Lineup, the Map and Keybinds. Dragged by any part of it that isn't something else (out of
/// the game's window too, as any window), and sized by its edges where it's one that is; its cross at its top right.
public sealed class MiddleWindow
{
    public const float Margin = 14f;
    private float2 _size;

    /// Begun (End whatever it gives), so big inside its frame at 1080 lines (where that is, and how big, given back); sized: that's its size only to start with. False: nothing of it's to be drawn.
    public bool Begin(string id, float2 screen, float2 size, bool sized, ref bool shown, out ImDrawListPtr draw, out float2 at, out float k, out float2 box)
    {
        k = MathF.Min(S(1f), screen.X / 1920f);
        var rim = Casing.Rim(k);
        var wanted = new float2(MathF.Round(MathF.Min(size.X * k + rim * 2f, screen.X)), MathF.Round(MathF.Min(size.Y * k + rim * 2f, screen.Y * 0.92f)));
        ImGui.SetNextWindowPos(screen * 0.5f, ImGuiCond.FirstUseEver, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(wanted, sized ? ImGuiCond.FirstUseEver : ImGuiCond.Always);
        if (sized)
            ImGui.SetNextWindowSizeConstraints(new float2(560f, 320f) * k, new float2(float.MaxValue, float.MaxValue));
        // (Another page of it, wider or narrower: about the same middle. Longer than there's room for under it: moved up.)
        else if (_size.X > 0f && (_size.X != wanted.X || _size.Y != wanted.Y) && ImGui.Internal.FindWindowByName(id) is var was && !was.IsNull())
        {
            var to = _size.X != wanted.X ? was.Pos + (_size - wanted) * 0.5f : was.Pos;
            var foot = ImGui.GetMainViewport().Pos.Y + screen.Y;
            if (was.Pos.Y + _size.Y <= foot && to.Y + wanted.Y > foot)
                to.Y = foot - wanted.Y;
            ImGui.SetNextWindowPos(new float2(MathF.Round(to.X), MathF.Round(to.Y)), ImGuiCond.Always);
        }

        _size = wanted;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushFont(WordFont, 14f * k);
        var open = ImGui.Begin(id, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoDocking | (sized ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoResize));
        (draw, at, box) = (ImGui.GetWindowDrawList(), ImGui.GetWindowPos(), ImGui.GetWindowSize());
        if (!open)
            return false;
        draw.AddRectFilled(at, at + box, Surface.WithAlpha(1f));
        Casing.Draw(draw, at, at + box, rim);
        (at, box) = (at + new float2(rim, rim), box - new float2(rim, rim) * 2f);
        if (SidePanel.Cross(draw, at + new float2(box.X - 6f * k, 9f * k), k))
            shown = false;
        return true;
    }

    public void End()
    {
        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleVar(3);
    }

    /// Its name, at its top left: how far across that reaches.
    public static float Name(ImDrawListPtr draw, float2 at, float k, string name)
    {
        var type = 21f * k * HeadingScale;
        var box = Canvas.TextSize(PlateFont, type, name);
        draw.AddText(PlateFont, type, new float2(at.X + Margin * k, at.Y + 25f * k - box.Y * 0.5f), Text, name);
        return at.X + Margin * k + box.X;
    }
}
