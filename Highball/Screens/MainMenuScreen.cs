using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The main menu. Step 2 builds it; for now it says so, and Esc quits.
public sealed class MainMenuScreen : Screen
{
    public override void Update(float dt)
    {
        if (Keyboard.Pressed(ImGuiKey.Escape))
            Game.Instance.Quit();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Background);
        var left = size.X * 0.5f - S(260f);
        var top = size.Y * 0.5f - S(60f);
        Canvas.Text(draw, Heavy, S(64f), new float2(left, top), Text, "HIGHBALL");
        Canvas.Spaced(draw, Medium, S(13f), new float2(left + S(3f), top + S(72f)), TextDim, "MAIN MENU: NEXT STEP", 0.3f);
        Canvas.Hints(draw, new float2(S(110f), size.Y - S(40f)), ("ESC", "Quit"));
    }
}
