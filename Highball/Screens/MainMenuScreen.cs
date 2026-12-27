using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The front door: the menus' pictures (MenuPictures) over the whole screen, and across its foot the console (MenuConsole), the game's
/// plate at its left and the choices on it as keys in their groups. A key's lamp is lit while it's pointed at or the arrows are at it;
/// otherwise none is. Quit, or Escape, asks first.
public sealed class MainMenuScreen : Screen
{
    /// A choice: its name, how high its letters are, where its key is (the group it's in; so far across and down that, and how much of
    /// it it takes, 0 to 1), and what it does.
    private readonly record struct Item(string Name, float Height, int Group, float4 At, Action Do);

    /// Each group's share of the console right of the plate.
    private static readonly float[] Groups = [0.27f, 0.5f, 0.23f];

    private readonly Item[] _items;
    private readonly ExitConfirm _confirm = new();

    /// Where each choice's key was when last drawn, and the choice the arrows are at (-1: none).
    private readonly (float2 Min, float2 Max)[] _keys;
    private int _at = -1;

    public MainMenuScreen()
    {
        const float Third = 1f / 3f;
        _items =
        [
            new("PLAY", 40f, 0, new float4(0f, 0f, 1f, 0.62f), () => Game.Instance.Push(new ScenarioScreen())),
            new("JOIN A GAME", 22f, 0, new float4(0f, 0.62f, 1f, 0.38f), () => Game.Instance.Push(new JoinScreen())),
            new("EDITOR", 20f, 1, new float4(0f, 0f, 0.5f, Third), () => Game.Instance.Push(new Editor.EditorScreen())),
            new("EDITOR_V4", 20f, 1, new float4(0f, Third, 0.5f, Third), () => Game.Instance.Push(new Editor.EditorScreen(v4: true))),
            new("EDITOR_V5", 20f, 1, new float4(0f, 2f * Third, 0.5f, Third), () => Game.Instance.Push(new Editor.EditorScreen(v5: true))),
            new("MODEL VIEWER", 20f, 1, new float4(0.5f, 0f, 0.5f, Third), () => MenuScreen.Leave(new ModelViewerScreen())),
            new("SETTINGS", 20f, 1, new float4(0.5f, Third, 0.5f, Third), () => Game.Instance.Push(new SettingsScreen())),
            new("VERSIONS", 20f, 1, new float4(0.5f, 2f * Third, 0.5f, Third), () => Game.Instance.Push(new VersionsScreen())),
            new("CREDITS", 20f, 2, new float4(0f, 0f, 1f, 0.5f), () => Game.Instance.Push(new CreditsScreen())),
            new("QUIT", 20f, 2, new float4(0f, 0.5f, 1f, 0.5f), () => _confirm.Toggle()),
        ];
        _keys = new (float2, float2)[_items.Length];
    }

    public override void Enter() => AudioEngine.PlayMusic(MusicTrack.Menu);

    public override void Resume()
    {
        AudioEngine.PlayMusic(MusicTrack.Menu);
        _at = -1;
    }

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            _confirm.Toggle();
        _confirm.Update();
        if (_confirm.Open)
            return;

        // (The pointer moved: it has the choice, not the arrows.)
        if (Frame.MouseMoved)
            _at = -1;
        var across = Way(ImGuiKey.RightArrow, ImGuiKey.D) - Way(ImGuiKey.LeftArrow, ImGuiKey.A);
        var down = Way(ImGuiKey.DownArrow, ImGuiKey.S) - Way(ImGuiKey.UpArrow, ImGuiKey.W);
        if (across != 0 || down != 0)
        {
            var to = _at < 0 ? 0 : Next(across, across != 0 ? 0 : down);
            if (to != _at)
                Sfx.Hover();
            _at = to;
        }

        if (_at < 0 || !Keyboard.Pressed(ImGuiKey.Enter) && !Keyboard.Pressed(ImGuiKey.KeypadEnter) && !Keyboard.Pressed(ImGuiKey.Space))
            return;
        Sfx.Select();
        _items[_at].Do();

        static int Way(ImGuiKey arrow, ImGuiKey letter) => Keyboard.Pressed(arrow, true) || Keyboard.Pressed(letter, true) ? 1 : 0;
    }

    /// The key the arrows go to from the one they're at: the nearest that way, one across from it before one off to the side.
    private int Next(int across, int down)
    {
        var (from, best, nearest) = (Middle(_at), _at, float.MaxValue);
        for (var i = 0; i < _keys.Length; i++)
        {
            var off = Middle(i) - from;
            var (along, aside) = across != 0 ? (off.X * across, MathF.Abs(off.Y)) : (off.Y * down, MathF.Abs(off.X));
            if (i == _at || along < 2f || along + aside * 3f >= nearest)
                continue;
            (best, nearest) = (i, along + aside * 3f);
        }

        return best;

        float2 Middle(int i) => (_keys[i].Min + _keys[i].Max) * 0.5f;
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var k = MenuParts.Framed(size);
        MenuPictures.Draw(draw, size);
        var (from, to) = MenuConsole.Draw(draw, size, k);

        const float Inset = MenuConsole.Inset, Gap = 4f;
        var chosen = -1;
        var left = from.X;
        for (var g = 0; g < Groups.Length; g++)
        {
            var right = g == Groups.Length - 1 ? to.X : MathF.Round(left + (to.X - from.X) * Groups[g]);
            var (min, max) = (new float2(left, from.Y) + new float2(Inset, Inset) * k, new float2(right, to.Y) - new float2(Inset, Inset) * k);
            var room = max - min + new float2(Gap, Gap) * k;
            for (var i = 0; i < _items.Length; i++)
            {
                var item = _items[i];
                if (item.Group != g)
                    continue;
                var a = min + new float2(room.X * item.At.X, room.Y * item.At.Y);
                var b = a + new float2(room.X * item.At.Z, room.Y * item.At.W) - new float2(Gap, Gap) * k;
                _keys[i] = (a, b);
                if (Key(draw, i, a, b, k))
                    chosen = i;
            }

            if (g < Groups.Length - 1)
                MenuConsole.Divide(draw, right, from.Y, to.Y);
            left = right + 2f;
        }

        if (chosen >= 0)
            _items[chosen].Do();
        _confirm.Draw(size, () => Game.Instance.Quit());
    }

    /// A choice's key, its lamp at its left: whether it's clicked.
    private bool Key(ImDrawListPtr draw, int i, float2 min, float2 max, float k)
    {
        ImGui.SetCursorScreenPos(min);
        var pressed = ImGui.InvisibleButton($"##choice{i}", max - min);
        var (held, on) = (ImGui.IsItemActive(), ImGui.IsItemHovered() || i == _at);
        Bevel(draw, min, max, held ? Well : on ? RaisedHover : Raised, held);
        var lamp = new float2(min.X + 14f * k, (min.Y + max.Y) * 0.5f - 4f * k);
        if (on)
            draw.AddRectFilled(lamp, lamp + new float2(8f, 8f) * k, Accent);
        else
            Bevel(draw, lamp, lamp + new float2(8f, 8f) * k, Well, true);
        MenuParts.Heading(draw, _items[i].Height, (min + max) * 0.5f, k, on ? Accent : Text, _items[i].Name, Align.Center);
        return pressed;
    }
}
