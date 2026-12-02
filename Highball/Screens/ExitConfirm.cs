using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Asked before leaving a game or the editor (Escape): the screen dimmed, a card in its middle asking whether to exit, Confirm and
/// Cancel under it. While it's up nothing under it's clicked or keyed; Enter confirms, Escape (Toggle) takes it away.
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
        draw.AddRectFilled(new float2(0f, 0f), size, Rgba.Black.WithAlpha(0.6f));

        const string question = "Are you sure you want to exit?";
        var (pad, gap, button) = (S(32f), S(12f), new float2(S(180f), S(44f)));
        var words = Frame.CapsSize(Frame.TextSize, question);
        var width = MathF.Max(words.X, button.X * 2f + gap) + pad * 2f;
        var height = pad + words.Y + S(28f) + button.Y + pad;
        var min = (size - new float2(width, height)) * 0.5f;
        var max = min + new float2(width, height);
        Frame.Panel(draw, min, max);
        Frame.Caps(draw, Frame.TextSize, new float2((min.X + max.X - words.X) * 0.5f, min.Y + pad), Frame.Words, question);
        var buttonsTop = max.Y - pad - button.Y;
        var buttonsLeft = (min.X + max.X - button.X * 2f - gap) * 0.5f;
        var confirm = Frame.Button(draw, new float2(buttonsLeft, buttonsTop), new float2(buttonsLeft + button.X, buttonsTop + button.Y), "Confirm", primary: true);
        var cancel = Frame.Button(draw, new float2(buttonsLeft + button.X + gap, buttonsTop), new float2(buttonsLeft + button.X * 2f + gap, buttonsTop + button.Y), "Cancel", back: true);
        Keyboard.PointerBlocked = true;
        Frame.EndCover();

        if (cancel)
            Open = false;
        else if (confirm)
        {
            Open = false;
            exit();
        }
    }
}
