using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The front door: a column of buttons in a panel on the left, the pictures (MenuPictures) beside it.
public sealed class MainMenuScreen : MenuScreen
{
    private readonly Menu _menu = new();

    public MainMenuScreen()
    {
        _menu.Add(new MenuItem { Label = "Singleplayer", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: false)) });
        _menu.Add(new MenuItem { Label = "Multiplayer", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: true)), SeparatorAfter = true });
        _menu.Add(new MenuItem { Label = "Editor", OnSelect = () => Leave(new Editor.EditorScreen()) });
        _menu.Add(new MenuItem { Label = "Model Viewer", OnSelect = () => Leave(new ModelViewerScreen()), SeparatorAfter = true });
        _menu.Add(new MenuItem { Label = "Settings", OnSelect = () => Game.Instance.Push(new SettingsScreen()) });
        _menu.Add(new MenuItem { Label = "Quit", OnSelect = () => Game.Instance.Quit() });
    }

    protected override string? BackLabel => null;

    /// Escape on the front page moves to Quit rather than leaving.
    protected override void Back() => _menu.Selected = _menu.Items.Count - 1;

    public override void Update(float dt)
    {
        _menu.Update();
        base.Update(dt);
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var columnMax = new float2(min.X + S(330f), max.Y);
        Frame.Panel(draw, min, columnMax);
        var pad = S(22f);
        _menu.Draw(draw, min + new float2(pad, pad), new float2(columnMax.X - pad, max.Y - pad));
        MenuPictures.Draw(draw, new float2(columnMax.X + Gap, min.Y), max);
    }
}
