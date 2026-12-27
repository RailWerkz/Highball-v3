using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// What's over a game or the editor while its world's made ready: the menus' pictures still going over the whole screen, and across its foot
/// the menu's console (MenuConsole), the route's name on it, what's being done (a host's answer, or LoadingWords) under that, and a bar
/// that fills as the world's prepared. It shows at least MinimumShow, stays till the world's been ready a moment, then fades off
/// the world and lets the pictures go. Nothing under it's clicked or keyed while it's up.
public sealed class LoadingScreen
{
    /// How long it shows at least, how long the world has to have been ready, how long it fades out over (seconds).
    private const double MinimumShow = 1.2, Steady = 0.3, FadeOut = 0.5;

    private double _since = -1.0, _readySince = -1.0, _fadingSince = -1.0;
    private float _shown, _peak;
    private readonly LoadingWords _words = new();
    private bool _done;

    /// Whether the world under it still can't be used (up, and not yet fading out).
    public bool Holding => !_done && _fadingSince < 0.0;

    /// The cover drawn over a screen so big: the route's name, what's being waited on (none: the world's being made ready), and the
    /// world (none: not opened yet, or, editing in 2D, none to wait for).
    public void Draw(float2 size, string name, string? waiting, RouteWorld? world, bool wanted = true)
    {
        if (_done)
            return;
        var now = Tween.Now;
        if (_since < 0.0)
        {
            _since = now;
            AudioEngine.PlayMusic(MusicTrack.Loading);
        }

        // (How far on it is: a little for each step before the world's ground, then its patches and tiles as they're done.)
        var pending = world?.Preparing;
        var target = waiting is not null ? 0.05f : world is null ? (wanted ? 0.1f : 1f) : pending is not { } remaining ? 0.15f
            : 0.25f + 0.7f * (1f - remaining / MathF.Max(_peak = MathF.Max(_peak, remaining), 1f));
        var ready = waiting is null && (world is null ? !wanted : world.Ready);
        if (ready && _readySince < 0.0)
            _readySince = now;
        else if (!ready)
            _readySince = -1.0;
        if (_fadingSince < 0.0 && ready && now - _readySince >= Steady && now - _since >= MinimumShow)
        {
            _fadingSince = now;
            AudioEngine.PlayMusic(MusicTrack.None);
        }
        if (_fadingSince >= 0.0)
            target = 1f;
        _shown = MathF.Max(_shown, _shown + (target - _shown) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 4f)));
        var opacity = _fadingSince < 0.0 ? 1f : 1f - (float)Math.Clamp((now - _fadingSince) / FadeOut, 0.0, 1.0);
        if (opacity <= 0f)
        {
            _done = true;
            MenuPictures.Release();
            return;
        }

        if (_fadingSince < 0.0)
            Keyboard.Hold();
        // (Fading out, the world's let through: clicks go to it.)
        var draw = Frame.BeginCover("##loading"u8, size, _fadingSince < 0.0);
        MenuPictures.Draw(draw, size, opacity);

        // (Fading out, the console goes down past the screen's foot as the pictures go.)
        var k = MenuParts.Framed(size);
        var gone = 1f - opacity;
        var (from, to) = MenuConsole.Draw(draw, size, k, Tween.ReduceMotion ? 0f : gone * gone);
        var (left, right) = (from.X + 30f * k, to.X - 30f * k);
        MenuParts.Heading(draw, 46f, new float2(left, from.Y + 46f * k), k, Text, name);
        var doing = _fadingSince >= 0.0 ? "Ready" : waiting ?? (wanted || world is not null ? _words.Now(world) : "Opening the map");
        MenuParts.Words(draw, 20f, new float2(left, from.Y + 107f * k), k, TextDim, doing);
        var share = Math.Clamp(_shown, 0f, 1f);
        MenuParts.Figures(draw, 18f, new float2(right, from.Y + 107f * k), k, Text, $"{share * 100f:0}%", Align.Right);
        var (min, max) = (new float2(left, from.Y + 132f * k), new float2(right, from.Y + 152f * k));
        Bevel(draw, min, max, Well, true);
        if (share > 0f)
            draw.AddRectFilled(min + new float2(k, k), new float2(min.X + k + (max.X - min.X - 2f * k) * share, max.Y - k), Accent);

        Frame.EndCover();
    }
}
