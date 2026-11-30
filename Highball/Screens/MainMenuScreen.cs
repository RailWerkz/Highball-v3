using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The front door.
public sealed class MainMenuScreen : MenuScreen
{
    public MainMenuScreen() : base("MAIN MENU")
    {
        Menu.ShowHeader = false;
        Menu.Add(new MenuItem { Label = "SINGLEPLAYER", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: false)) });
        Menu.Add(new MenuItem { Label = "MULTIPLAYER", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: true)), SeparatorAfter = true });
        Menu.Add(new MenuItem { Label = "EDITOR", OnSelect = () => Game.Instance.Push(new Editor.EditorScreen()) });
        Menu.Add(new MenuItem { Label = "MODEL VIEWER", OnSelect = () => Game.Instance.Push(new ModelViewerScreen()), SeparatorAfter = true });
        Menu.Add(new MenuItem { Label = "SETTINGS", OnSelect = () => Game.Instance.Push(new SettingsScreen()) });
        Menu.Add(new MenuItem { Label = "QUIT", OnSelect = () => Game.Instance.Quit() });
    }

    /// Escape on the main menu moves to Quit rather than leaving.
    protected override void Back() => Menu.Selected = Menu.Items.Count - 1;

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        base.Draw(draw, size);
        Canvas.Text(draw, Heavy, S(34f), new float2(MenuX(size), MenuTop(size) - S(70f)), Text, "HIGHBALL", Align.Right);
        Canvas.Text(draw, Mono, S(12f), new float2(size.X - S(40f), size.Y - S(40f)), TextFaint,
            $"v{typeof(MainMenuScreen).Assembly.GetName().Version?.ToString(3)}", Align.Right);
    }

    /// Centred on the window, but never up into the title or down into the key hints.
    protected override float MenuTop(float2 size)
    {
        var height = Menu.ListHeight;
        var min = S(130f);
        var max = MathF.Max(min, size.Y - S(90f) - height);
        return Math.Clamp((size.Y - height) * 0.5f, min, max);
    }
}
