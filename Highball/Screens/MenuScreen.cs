using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The frame every menu page past the front one shares, as the front page looks: the pictures behind it (MenuPictures.Backdrop), the
/// page's name large at its top left, the page's own panels under it (DrawPage), and along its foot the way back on the left and what the
/// page is for on the right (Primary), and a second button left of it if the page has one (Secondary). Escape goes back.
public abstract class MenuScreen : Screen
{
    /// The page's name, at its top.
    protected abstract string Title { get; }

    /// The page's button on the right of its foot (what it's for), if it has one; and whether it can be pressed now.
    protected virtual string? Primary => null;
    protected virtual bool PrimaryEnabled => true;
    protected virtual void OnPrimary() { }

    /// A second button left of the primary one (none: no second), whether it can be clicked, and what it does.
    protected virtual string? Secondary => null;
    protected virtual bool SecondaryEnabled => true;
    protected virtual void OnSecondary() { }

    /// The way back's label.
    protected virtual string BackLabel => "Back";

    public override void Enter() => AudioEngine.PlayMusic(MusicTrack.Menu);

    /// Back from a game or the editor: the menus' music again.
    public override void Resume() => AudioEngine.PlayMusic(MusicTrack.Menu);

    protected virtual void Back() => Game.Instance.Pop();

    /// A screen that isn't a menu's opened over the menus: their pictures let go first.
    public static void Leave(Screen screen)
    {
        MenuPictures.Release();
        Game.Instance.Push(screen);
    }

    public override void Update(float dt)
    {
        if (!Keyboard.Pressed(ImGuiKey.Escape))
            return;
        Sfx.Back();
        Back();
    }

    /// The margin round the whole, and the gap between its parts.
    protected static float Margin => S(64f);
    protected static float Gap => S(16f);

    /// How far a page of text is moved this frame by the keys (down and up) and, with the pointer over it (min to max), the mouse wheel:
    /// a step each.
    protected static float Scrolled(float2 min, float2 max)
    {
        var steps = (Keyboard.Pressed(ImGuiKey.DownArrow, true) ? 1f : 0f) - (Keyboard.Pressed(ImGuiKey.UpArrow, true) ? 1f : 0f);
        if (Frame.Over(min, max))
            steps -= ImGui.GetIO().MouseWheel;
        return steps * S(90f);
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        MenuPictures.Backdrop(draw, size);

        // (The page's name, large, with a shadow under it.)
        var titleSize = S(64f);
        var titleText = Canvas.TextSize(Heavy, titleSize, Title.ToUpperInvariant());
        var titleAt = new float2(Margin, S(48f));
        Canvas.Shadowed(draw, Heavy, titleSize, titleAt, Frame.Words, Title.ToUpperInvariant());

        // (Along the foot, the way back and what the page is for.)
        var button = new float2(S(260f), S(44f));
        var footY = size.Y - Margin - button.Y;
        if (Frame.Button(draw, new float2(Margin, footY), new float2(Margin + button.X, footY + button.Y), BackLabel, back: true))
            Back();
        if (Primary is { } primary)
        {
            var min = new float2(size.X - Margin - button.X, footY);
            if (Frame.Button(draw, min, min + button, primary, primary: true, enabled: PrimaryEnabled))
                OnPrimary();
        }

        if (Secondary is { } secondary)
        {
            var min = new float2(size.X - Margin - button.X * 2f - Gap, footY);
            if (Frame.Button(draw, min, min + button, secondary, enabled: SecondaryEnabled))
                OnSecondary();
        }

        DrawPage(draw, new float2(Margin, titleAt.Y + titleText.Y + S(24f)), new float2(size.X - Margin, footY - S(24f)));
    }

    /// The page's own panels, between min and max.
    protected abstract void DrawPage(ImDrawListPtr draw, float2 min, float2 max);
}
