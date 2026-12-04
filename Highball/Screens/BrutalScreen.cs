using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.Screens;

/// The BRUTAL logo on black before anything else (at least 2.5 seconds, as BRUTAL's licence requires), carrying on from the splash shown
/// while the GPU started, then FMOD's (its attribution) crossing over from halfway through the game starting's music, till it ends
/// (Game.FmodFrom, Game.LogoUntil; all timed from the game's start). Not skippable.
public sealed class BrutalScreen : Screen
{
    /// The logo's file, and how wide it's drawn on a screen so wide at an interface scale.
    public const string LogoFile = "Vendor/Brutal/LOGO_BRUTAL_WHT.png";
    public static float LogoWidth(float screen, float scale) => MathF.Min(screen * 0.4f, 720f * scale);

    /// FMOD's logo (white), drawn a little smaller.
    private const string FmodFile = "Vendor/Fmod/FMOD Logo White - Transparent Background.png";
    private const float FmodShare = 0.6f;

    private Texture2D? _logo, _fmod;
    private ImTextureRef _logoRef, _fmodRef;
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

        try
        {
            _fmod = Texture2D.LoadFile(ContentPath.Get(FmodFile), false, true);
            _fmodRef = Game.Instance.AddTexture(_fmod);
        }
        catch (Exception e)
        {
            Log.Error($"FMOD logo: {e.Message}");
        }
    }

    public override void Exit()
    {
        if (_logo is not null)
        {
            Game.Instance.RemoveTexture(_logoRef);
            _logo.Dispose();
        }

        if (_fmod is not null)
        {
            Game.Instance.RemoveTexture(_fmodRef);
            _fmod.Dispose();
        }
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
        var t = Game.SinceLaunch;
        var width = LogoWidth(size.X, Style.Scale);
        if (_logo is not null)
            Logo(draw, size, _logoRef, _logo, width, Math.Min(t / Game.LogoFade, (Game.FmodFrom - t) / Game.LogoFade));
        if (_fmod is not null)
            Logo(draw, size, _fmodRef, _fmod, width * FmodShare, Math.Min((t - Game.FmodFrom) / Game.LogoFade, (Game.LogoUntil - t) / Game.LogoFade));
    }

    /// A logo so wide in the middle of the screen, faded in as far as fade says (0 to 1, clamped).
    private static void Logo(ImDrawListPtr draw, float2 size, ImTextureRef texture, Texture2D logo, float width, double fade)
    {
        var alpha = (float)Math.Clamp(fade, 0.0, 1.0);
        if (alpha <= 0f)
            return;
        var height = width * logo.Height / logo.Width;
        var min = new float2((size.X - width) * 0.5f, (size.Y - height) * 0.5f);
        draw.AddImage(texture, min, min + new float2(width, height), null, null, Rgba.White.WithAlpha(alpha));
    }
}
