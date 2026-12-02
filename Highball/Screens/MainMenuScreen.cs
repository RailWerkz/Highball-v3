using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The front door: the pictures (MenuPictures) filling the screen, darkened a little; the game's name large on the right; and on the
/// left, low down, a dark see-through panel (Frame.Panel) with the choices in a plain list, small capitals, the one picked on the accent
/// bar. The build (Versions) small in the bottom right corner. Picked by the
/// mouse or the keys (up and down); Escape moves to Quit rather than leaving.
public sealed class MainMenuScreen : Screen
{
    private readonly Menu _menu = new();

    public MainMenuScreen()
    {
        _menu.Add(new MenuItem { Label = "Singleplayer", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: false)) });
        _menu.Add(new MenuItem { Label = "Multiplayer", OnSelect = () => Game.Instance.Push(new PlayScreen(multiplayer: true)) });
        _menu.Add(new MenuItem { Label = "Editor", OnSelect = () => Game.Instance.Push(new Editor.EditorScreen()) });
        _menu.Add(new MenuItem { Label = "Model Viewer", OnSelect = () => MenuScreen.Leave(new ModelViewerScreen()) });
        _menu.Add(new MenuItem { Label = "Settings", OnSelect = () => Game.Instance.Push(new SettingsScreen()) });
        _menu.Add(new MenuItem { Label = "Versions", OnSelect = () => Game.Instance.Push(new VersionsScreen()) });
        _menu.Add(new MenuItem { Label = "Credits", OnSelect = () => Game.Instance.Push(new CreditsScreen()) });
        _menu.Add(new MenuItem { Label = "Quit", OnSelect = () => Game.Instance.Quit() });
    }

    public override void Enter() => AudioEngine.PlayMusic(MusicTrack.Menu);

    public override void Resume() => AudioEngine.PlayMusic(MusicTrack.Menu);

    public override void Update(float dt)
    {
        _menu.Update();
        if (!Keyboard.Pressed(ImGuiKey.Escape))
            return;
        Sfx.Back();
        _menu.Selected = _menu.Items.Count - 1;
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        MenuPictures.Backdrop(draw, size);

        // (The panel, low on the left.)
        var (row, pad, margin) = (S(32f), S(10f), S(64f));
        var height = pad + row * _menu.Items.Count + pad;
        var min = new float2(margin, size.Y - margin - height);
        var max = new float2(margin + S(380f), size.Y - margin);
        Frame.Panel(draw, min, max);

        var y = min.Y + pad;
        for (var i = 0; i < _menu.Items.Count; i++)
        {
            Choice(draw, i, new float2(min.X, y), new float2(max.X, y + row));
            y += row;
        }

        // (The name, large, on the right, with a shadow under it; the studio's, small, under its right end.)
        var (titleSize, title) = (S(120f), "HIGHBALL");
        var titleText = Canvas.TextSize(Heavy, titleSize, title);
        var titleAt = new float2(size.X * 0.68f - titleText.X * 0.5f, size.Y * 0.62f - titleText.Y * 0.5f);
        Canvas.Shadowed(draw, Heavy, titleSize, titleAt, Frame.Words, title);
        var (studioSize, studio) = (S(22f), "RailWerkz");
        var studioText = Canvas.TextSize(MonoBold, studioSize, studio);
        var studioAt = new float2(titleAt.X + titleText.X - studioText.X, titleAt.Y + titleText.Y);
        Canvas.Shadowed(draw, MonoBold, studioSize, studioAt, Frame.Dim, studio, lift: 2f);

        var version = Versions.Build;
        var versionSize = Canvas.TextSize(MonoBold, S(15f), version);
        Canvas.Text(draw, MonoBold, S(15f), size - new float2(S(24f), S(24f)) - versionSize, Rgba.White.WithAlpha(0.5f), version);
    }

    /// A choice's row across the panel, its words in small capitals at its left, on the accent bar while it's the one picked; the mouse over it picks it, a click carries it out.
    private void Choice(ImDrawListPtr draw, int i, float2 min, float2 max)
    {
        var item = _menu.Items[i];
        var over = Frame.Over(min, max);
        var moved = ImGui.GetIO().MouseDelta is var d && d.X * d.X + d.Y * d.Y > 0.5f;
        if (over && moved && _menu.Selected != i)
        {
            _menu.Selected = i;
            Sfx.Hover();
        }

        var lit = _menu.Selected == i;
        if (lit)
            Frame.Lit(draw, min, max);
        var text = Frame.CapsSize(Frame.TextSize, item.Label);
        Frame.Caps(draw, Frame.TextSize, new float2(min.X + S(14f), (min.Y + max.Y - text.Y) * 0.5f), lit ? Rgba.White : Frame.Words, item.Label);

        if (!over)
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (!Keyboard.Clicked())
            return;
        Sfx.Select();
        item.OnSelect?.Invoke();
    }
}
