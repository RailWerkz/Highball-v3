using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Asked before leaving a game, the editor (Escape) or the main menu (Quit): the screen dimmed, a panel in its middle asking whether to
/// exit, Confirm and Cancel under it. While it's up nothing under it's clicked or keyed; Enter confirms, Escape (Toggle) takes it away.
public sealed class ExitConfirm
{
    public bool Open { get; private set; }

    private bool _confirmed;

    /// Escape: up if it's down, down if it's up.
    public void Toggle()
    {
        Open = !Open;
        _confirmed = false;
        if (Open)
            Sfx.Select();
        else
            Sfx.Back();
    }

    /// Read in the screen's update, before the keys are held from everything else: Enter confirms.
    public void Update()
    {
        if (!Open || !(ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
            return;
        _confirmed = true;
        Sfx.Select();
    }

    /// The card drawn over a screen so big, if it's up; exit: what Confirm does.
    public void Draw(float2 size, Action exit)
    {
        if (!Open)
            return;
        if (_confirmed)
        {
            Open = false;
            exit();
            return;
        }

        Keyboard.Hold();
        var draw = Frame.BeginCover("##exitconfirm"u8, size);
        Keyboard.PointerBlocked = !ImGui.IsWindowHovered();
        draw.AddRectFilled(new float2(0f, 0f), size, Background.WithAlpha(0.62f));
        var picked = MenuParts.Question(draw, "exit", size * 0.5f, MenuParts.Scaled(size), "Are you sure you want to exit?", "Confirm", "Cancel");
        Keyboard.PointerBlocked = true;
        Frame.EndCover();

        if (picked == 1)
            Open = false;
        else if (picked == 0)
        {
            Open = false;
            exit();
        }
    }
}
