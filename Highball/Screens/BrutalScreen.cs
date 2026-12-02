using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.Screens;

/// The BRUTAL logo on black before anything else (at least 2.5 seconds, as BRUTAL's licence requires), for as long as the game starting's
/// music plays (Game.LogoUntil), carrying on from the splash shown while the GPU started (both timed from the game's start). Not
/// skippable.
public sealed class BrutalScreen : Screen
{
    /// The logo's file, and how wide it's drawn on a screen so wide at an interface scale.
    public const string LogoFile = "Vendor/Brutal/LOGO_BRUTAL_WHT.png";
    public static float LogoWidth(float screen, float scale) => MathF.Min(screen * 0.4f, 720f * scale);

    private Texture2D? _logo;
    private ImTextureRef _logoRef;
    private bool _leaving;

    public override void Enter()
    {
        try
        {
            _logo = Texture2D.LoadFile(ContentPath.Get(LogoFile), false, true);
            _logoRef = Game.Instance.AddTexture(_logo);
        }
        catch (Exception e)
        {
            Log.Error($"BRUTAL logo: {e.Message}");
        }
    }

    public override void Exit()
    {
        if (_logo is null)
            return;
        Game.Instance.RemoveTexture(_logoRef);
        _logo.Dispose();
    }

    public override void Update(float dt)
    {
        if (!_leaving && Game.SinceLaunch >= Game.LogoUntil)
        {
            _leaving = true;
            Game.Instance.Replace(new MainMenuScreen());
        }
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Rgba.Black);
        if (_logo is null)
            return;

        var t = Game.SinceLaunch;
        var alpha = (float)Math.Clamp(Math.Min(t / Game.LogoFade, (Game.LogoUntil - t) / Game.LogoFade), 0.0, 1.0);
        var width = LogoWidth(size.X, Style.Scale);
        var height = width * _logo.Height / _logo.Width;
        var min = new float2((size.X - width) * 0.5f, (size.Y - height) * 0.5f);
        draw.AddImage(_logoRef, min, min + new float2(width, height), null, null, Rgba.White.WithAlpha(alpha));
    }
}
