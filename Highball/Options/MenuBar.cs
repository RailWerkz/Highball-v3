using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Options;

/// A game's menu bar: ImGui's own, as the editor's is, across the top of the screen, hidden till the pointer's brought up to the top
/// edge, then slid down; kept while the pointer's on it or one of its menus is open, and slid away a moment after neither is. Begin and,
/// if it's drawn, the menus, then End.
public sealed class MenuBar
{
    private readonly Slide _slide = new();

    /// When it was last wanted (the pointer at the top edge or on it, or a menu open).
    private double _wantedAt = double.MinValue;

    /// Whether the pointer was on it, or one of its menus was open, last frame.
    private bool _held;

    /// How long it stays once it's no longer wanted, and how near the top edge the pointer has to come to bring it down.
    private const double Linger = 0.4;
    private const float Reach = 4f;

    /// The hairline along its foot (the editor's bar's).
    private static readonly Rgba Hairline = Rgba.Hex(0x2E3138);

    /// Its height, and how far down the screen its foot is now (nothing hidden), so what's put along the top keeps clear of it.
    public float Height { get; private set; }
    public float Bottom { get; private set; }

    /// Drawn this frame, its menus to be added (then End): whether it is.
    public bool Begin()
    {
        var io = ImGui.GetIO();
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(12f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        Height = ImGui.GetFontSize() + S(6f) * 2f;

        var pointer = io.MousePos;
        var atTop = pointer.Y >= 0f && pointer.Y <= S(Reach) && pointer.X >= 0f && pointer.X < io.DisplaySize.X;
        if (atTop || _held)
            _wantedAt = Tween.Now;
        var slid = _slide.Update(Tween.Now - _wantedAt < Linger);
        Bottom = Height * slid;
        if (!_slide.Seen)
        {
            ImGui.PopStyleVar(4);
            return false;
        }

        ImGui.SetNextWindowPos(new float2(0f, -Height * (1f - slid)));
        ImGui.SetNextWindowSize(new float2(io.DisplaySize.X, Height));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        PopOut.KeepNextIn();
        ImGui.Begin("##menubar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.MenuBar |
                                 ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar(3);
        ImGui.BeginMenuBar();
        return true;
    }

    /// Its menus added: finished, with a hairline along its foot.
    public void End()
    {
        _held = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByPopup)
                || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        ImGui.EndMenuBar();
        var list = ImGui.GetWindowDrawList();
        var (pos, width) = (ImGui.GetWindowPos(), ImGui.GetWindowSize().X);
        list.PushClipRect(new float2(0f, 0f), ImGui.GetIO().DisplaySize, false);
        list.AddLine(new float2(pos.X, pos.Y + Height - 0.5f), new float2(pos.X + width, pos.Y + Height - 0.5f), Hairline, 1f);
        list.PopClipRect();
        ImGui.End();
        ImGui.PopStyleVar(4);
    }

    /// Not drawn this frame (a screen over the game): let go at once.
    public void Hide() => _wantedAt = double.MinValue;
}
