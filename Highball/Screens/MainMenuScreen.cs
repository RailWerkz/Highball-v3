using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The front door. Single player, multiplayer and the route editor all end in a session: single player and editing
/// alone run the server on a thread here; multiplayer hosts one for others or joins someone else's.
public sealed class MainMenuScreen : MenuScreen
{
    public MainMenuScreen() : base("MAIN MENU")
    {
        Menu.ShowHeader = false;
        Menu.Add(new MenuItem { Label = "SINGLE PLAYER", OnSelect = () => Notify("Driving comes in step 8, once routes and the editor are in") })
            .Add(new MenuItem { Label = "MULTIPLAYER", OnSelect = () => Game.Instance.Push(new MultiplayerScreen()) })
            .Add(new MenuItem { Label = "ROUTE EDITOR", OnSelect = () => Notify("The route editor comes in step 4, your route in step 3"), SeparatorAfter = true })
            .Add(new MenuItem { Label = "SETTINGS", OnSelect = () => Game.Instance.Push(new SettingsScreen()) })
            .Add(new MenuItem { Label = "CREDITS", OnSelect = () => Game.Instance.Push(new CreditsScreen()) })
            .Add(new MenuItem { Label = "QUIT", OnSelect = () => Game.Instance.Quit() });
    }

    /// Escape on the main menu moves to Quit rather than leaving.
    protected override void Back() => Menu.Selected = Menu.Items.Count - 1;

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        base.Draw(draw, size);
        Canvas.Text(draw, Heavy, S(34f), new float2(MenuX(size), MenuTop(size) - S(70f)), Text, "HIGHBALL", Align.Right);
        Canvas.Text(draw, Mono, S(12f), new float2(size.X - S(40f), size.Y - S(40f)), TextFaint,
            $"v{typeof(MainMenuScreen).Assembly.GetName().Version?.ToString(3)} · protocol {Highball.Session.Protocol.Version}", Align.Right);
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
