using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The frame every menu page shares, after the old train sims' front ends: black, a framed band across the top with the game's name and
/// its version, and under it the page in a frame of its own: along its top, the way back on the left and what the page is for on the
/// right (Primary), then the page's own panels (DrawPage). Escape goes back.
public abstract class MenuScreen : Screen
{
    /// The page's button on the right of its top row (what it's for), if it has one; and whether it can be pressed now.
    protected virtual string? Primary => null;
    protected virtual bool PrimaryEnabled => true;
    protected virtual void OnPrimary() { }

    /// The way back's label (none: the front page, with nothing to go back to).
    protected virtual string? BackLabel => "Back";

    public override void Enter() => AudioEngine.PlayMusic(MusicTrack.Menu);

    protected virtual void Back() => Game.Instance.Pop();

    /// A screen that isn't a menu's opened over the menus: their pictures let go first.
    protected static void Leave(Screen screen)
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
    protected static float Margin => S(24f);
    protected static float Gap => S(16f);

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Rgba.Black);

        // (The name across the top, its version under it.)
        var headMin = new float2(Margin, Margin);
        var headMax = new float2(size.X - Margin, Margin + S(96f));
        Frame.Box(draw, headMin, headMax);
        var title = Canvas.TextSize(Regular, S(44f), "Highball");
        var version = $"v{typeof(MenuScreen).Assembly.GetName().Version?.ToString(3)}";
        var versionSize = Canvas.TextSize(Regular, S(19f), version);
        var titleY = headMin.Y + (headMax.Y - headMin.Y - title.Y - versionSize.Y) * 0.5f;
        Canvas.Text(draw, Regular, S(44f), new float2((headMin.X + headMax.X - title.X) * 0.5f, titleY), Frame.TitleColour, "Highball");
        Canvas.Text(draw, Regular, S(19f), new float2((headMin.X + headMax.X - versionSize.X) * 0.5f, titleY + title.Y), Text, version);

        // (The page's frame, and along its top the way back and what the page is for.)
        var pageMin = new float2(Margin, headMax.Y + Gap);
        var pageMax = new float2(size.X - Margin, size.Y - Margin);
        Frame.Box(draw, pageMin, pageMax);
        var inner = pageMin + new float2(Frame.Pad, Frame.Pad);
        var innerMax = pageMax - new float2(Frame.Pad, Frame.Pad);
        if (BackLabel is not null || Primary is not null)
        {
            var button = new float2(S(220f), S(40f));
            if (BackLabel is { } back && Frame.Button(draw, inner, inner + button, "< " + back))
                Back();
            if (Primary is { } primary)
            {
                var min = new float2(innerMax.X - button.X, inner.Y);
                if (Frame.Button(draw, min, min + button, primary + " >", primary: true, enabled: PrimaryEnabled))
                    OnPrimary();
            }

            inner.Y += button.Y + Gap;
        }

        DrawPage(draw, inner, innerMax);
    }

    /// The page's own panels, between min and max.
    protected abstract void DrawPage(ImDrawListPtr draw, float2 min, float2 max);
}
