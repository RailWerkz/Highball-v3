using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The window every menu page past the front one is: the pictures behind it (MenuPictures), the game's own bolted frame (Casing), the
/// page's name at its top with its tabs beside it (DrawTop) and the cross that goes back, its panels under that (DrawPage), and, where
/// the page has any, its keys along the foot (DrawFoot), what it's for on the right (Primary). Escape goes back too.
public abstract class MenuScreen : Screen
{
    /// The page's name, at its top.
    protected abstract string Title { get; }

    /// The page's key on the right of its foot (what it's for), if it has one; and whether it can be pressed now.
    protected virtual string? Primary => null;
    protected virtual bool PrimaryEnabled => true;
    protected virtual void OnPrimary() { }

    /// Whether the menus' pictures are behind it; else its frame's round the whole screen, and its panels are all it covers.
    protected virtual bool Pictured => true;

    /// How wide the window is at 1080 lines, whether it's keys along its foot, and how many times their size what's in it is drawn.
    protected virtual float Wide => 1820f;
    protected virtual bool Footed => false;
    protected virtual float ScaleOf(float2 size) => MenuParts.Scaled(size);

    /// How far in from its edges what's in the window stands, how far down its panels start, how much its foot takes, and how tall the keys there are.
    protected const float Margin = 36f, Top = 90f, Foot = 100f, KeyTall = 36f;

    /// How high the letters on those keys are: as on the small ones beside them (Instruments.Key).
    protected const float KeyWords = 15f;

    /// Whether a list was open when last drawn: Escape puts that away.
    private bool _listOpen;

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
        if (!Keyboard.Pressed(ImGuiKey.Escape) || _listOpen)
            return;
        Sfx.Back();
        Back();
    }

    /// Whether the keys are the page's: no list open.
    protected bool KeysFree => !_listOpen;

    /// Which way a list's pick is moved this frame by the arrows (-1 up, 1 down, 0 neither), and whether Enter opens it.
    protected int Moved() => _listOpen ? 0 : (Keyboard.Pressed(ImGuiKey.DownArrow, true) ? 1 : 0) - (Keyboard.Pressed(ImGuiKey.UpArrow, true) ? 1 : 0);
    protected bool Entered() => !_listOpen && (Keyboard.Pressed(ImGuiKey.Enter) || Keyboard.Pressed(ImGuiKey.KeypadEnter));

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var k = MenuParts.Framed(size);
        var box = Pictured ? new float2(MathF.Min(Wide * k, size.X - 100f * k), size.Y - 80f * k) : size;
        var min = new float2(MathF.Round((size.X - box.X) * 0.5f), MathF.Round((size.Y - box.Y) * 0.5f));
        var max = min + box;
        var (from, to) = (min + new float2(Margin, Top) * k, max - new float2(Margin, Footed ? Foot : Margin) * k);
        if (Pictured)
        {
            MenuPictures.Draw(draw, size);
            draw.AddRectFilled(min, max, Surface.WithAlpha(1f));
        }
        else
        {
            draw.AddRectFilled(min, new float2(max.X, from.Y), Surface.WithAlpha(1f));
            draw.AddRectFilled(new float2(min.X, to.Y), max, Surface.WithAlpha(1f));
            draw.AddRectFilled(new float2(min.X, from.Y), new float2(from.X, to.Y), Surface.WithAlpha(1f));
            draw.AddRectFilled(new float2(to.X, from.Y), new float2(max.X, to.Y), Surface.WithAlpha(1f));
        }

        Casing.Draw(draw, min, max, Casing.Rim(k));
        var wide = MenuParts.Heading(draw, 30f, new float2(from.X, min.Y + 51f * k), k, Text, Title);
        DrawTop(draw, from.X + MathF.Max(300f * k, wide + 48f * k), min.Y + 30f * k, k);
        var back = SidePanel.Cross(draw, new float2(to.X + 6f * k, min.Y + 29f * k), k * 1.5f);
        WidgetSounds.Quiet();
        if (back)
            Sfx.Back();

        DrawPage(draw, from, to, ScaleOf(size));
        if (Footed)
        {
            var keys = max.Y - (17f + 23f + KeyTall) * k;
            var right = to.X;
            if (Primary is { } primary)
            {
                right -= 190f * k;
                if (MenuParts.Key(draw, "##primary", primary, new float2(right, keys), new float2(to.X, keys + KeyTall * k), k, KeyWords, primary: true, enabled: PrimaryEnabled))
                    OnPrimary();
            }

            DrawFoot(draw, new float2(from.X, keys), new float2(right, keys + KeyTall * k), k);
        }

        _listOpen = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup);
        if (back)
            Back();
    }

    /// What's beside the page's name (its tabs), from so far across and down.
    protected virtual void DrawTop(ImDrawListPtr draw, float left, float top, float k) { }

    /// The rest of the foot's keys, left of what the page is for.
    protected virtual void DrawFoot(ImDrawListPtr draw, float2 min, float2 max, float k) { }

    /// The page's own panels, between min and max.
    protected abstract void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k);
}
