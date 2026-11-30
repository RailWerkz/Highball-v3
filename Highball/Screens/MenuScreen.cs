using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The frame every menu shares: its title, the menu, panels on the right, and key hints along the bottom.
public abstract class MenuScreen : Screen
{
    protected Menu Menu { get; }

    protected MenuScreen(string title)
    {
        Menu = new Menu(title) { OnBack = Back };
    }

    public override void Enter()
    {
        AudioEngine.PlayMusic(MusicTrack.Menu);
        Menu.Open();
    }

    public override void Resume() => Menu.Open();

    protected virtual void Back() => Game.Instance.Pop();

    public override void Update(float dt) => Menu.Update();

    /// The menu's anchor: its right edge for front pages, its left edge for rows.
    protected virtual float MenuX(float2 size) => Menu.Look == MenuLook.Hero ? size.X * 0.3f : S(110f);

    protected virtual float MenuTop(float2 size) => size.Y * 0.2f;

    /// How far up from the bottom the key hints sit, how far a settings card's plate reaches past its rows, and the gap kept between the
    /// card and the hints.
    private const float HintsUp = 40f, CardPad = 16f, CardGap = 48f;

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Background);
        // (A settings card no taller than the window has room for above the key hints, its plate's padding and a clear gap between: past
        // that it scrolls.)
        if (Menu.Look == MenuLook.Rows)
            Menu.MaxListHeight = MathF.Max(S(52f), size.Y - MenuTop(size) - (Menu.ShowHeader ? S(84f) : 0f) - S(HintsUp + CardPad + CardGap));
        Menu.Draw(draw, MenuX(size), MenuTop(size));
        DrawRight(draw, size);
        Canvas.Hints(draw, new float2(S(110f), size.Y - S(HintsUp)), HintKeys());
    }

    protected virtual (string Key, string Action)[] HintKeys() => [("ENTER", "Select"), ("ESC", "Back")];

    /// Panels to the right of the menu.
    protected virtual void DrawRight(ImDrawListPtr draw, float2 size) { }

}
