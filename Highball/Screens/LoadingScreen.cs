using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// What's over a game or the editor while its world's made ready: the menus' pictures still going, the route's name low on the left
/// over a bar across the foot of the screen that fills as the world's prepared (a light running along what's filled), what's being
/// loaded under its middle (a host's answer, the ground, the track, the roads). It shows at least MinimumShow, stays till the world's been ready a moment, then fades off
/// the world and lets the pictures go. Nothing under it's clicked or keyed while it's up.
public sealed class LoadingScreen
{
    /// How long it shows at least, how long the world has to have been ready, how long it fades out over (seconds).
    private const double MinimumShow = 1.2, Steady = 0.3, FadeOut = 0.5;

    private double _since = -1.0, _readySince = -1.0, _fadingSince = -1.0;
    private float _shown, _peak;
    private bool _done;

    /// Whether the world under it still can't be used (up, and not yet fading out).
    public bool Holding => !_done && _fadingSince < 0.0;

    /// Whether its music's left playing as it fades out (for the camera's coming in to end: ArrivalCamera), not stopped.
    public bool KeepMusic { get; set; }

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
            if (!KeepMusic)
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
        MenuPictures.Backdrop(draw, size, opacity);

        // (The foot darkened for the words and the bar to read.)
        var shade = size.Y * 0.35f;
        draw.AddRectFilledMultiColor(new float2(0f, size.Y - shade), size, Rgba.Black.WithAlpha(0f), Rgba.Black.WithAlpha(0f),
            Rgba.Black.WithAlpha(0.75f * opacity), Rgba.Black.WithAlpha(0.75f * opacity));

        var margin = S(64f);
        var (left, right, barTop) = (margin, size.X - margin, size.Y - margin - S(6f));
        var barBottom = barTop + S(6f);
        var title = name.ToUpperInvariant();
        var titleSize = Canvas.TextSize(Heavy, S(56f), title);
        var titleAt = new float2(left, barTop - S(24f) - titleSize.Y);
        Canvas.Shadowed(draw, Heavy, S(56f), titleAt, Frame.Words.WithAlpha(opacity), title);

        // (The bar: its track, what's filled, and a light running along the filled part, clipped to it.)
        draw.AddRectFilled(new float2(left, barTop), new float2(right, barBottom), Rgba.White.WithAlpha(0.1f * opacity));
        var filled = left + (right - left) * Math.Clamp(_shown, 0f, 1f);
        draw.AddRectFilled(new float2(left, barTop), new float2(filled, barBottom), Frame.Bar.WithAlpha(opacity));
        // (No light with reduced motion.)
        if (filled > left && !Tween.ReduceMotion)
        {
            var run = S(260f);
            var at = left - run + (float)(now * S(520f) % (right - left + run));
            draw.PushClipRect(new float2(left, barTop), new float2(filled, barBottom), true);
            var clear = Rgba.White.WithAlpha(0f);
            var light = Rgba.White.WithAlpha(0.55f * opacity);
            draw.AddRectFilledMultiColor(new float2(at, barTop), new float2(at + run * 0.5f, barBottom), clear, light, light, clear);
            draw.AddRectFilledMultiColor(new float2(at + run * 0.5f, barTop), new float2(at + run, barBottom), light, clear, clear, light);
            draw.PopClipRect();
        }

        var loading = Loading(waiting, world, wanted, _fadingSince >= 0.0);
        var loadingSize = Frame.CapsSize(Frame.SmallSize, loading);
        Frame.Caps(draw, Frame.SmallSize, new float2((left + right - loadingSize.X) * 0.5f, barBottom + S(14f)), Frame.Dim.WithAlpha(opacity), loading);

        Frame.EndCover();
    }

    /// What's being loaded: what's waited on (a host), the world opened, its ground (the patches still to build), its track and its
    /// roads (the tiles still being read); done, ready.
    private static string Loading(string? waiting, RouteWorld? world, bool wanted, bool done)
    {
        if (done)
            return "Ready";
        if (waiting is not null)
            return waiting;
        if (world is null)
            return wanted ? "Opening the route" : "Opening the map";
        if (world.Terrain is not { } terrain)
            return "Reading the ground";
        if (terrain.Building > 0)
            return $"Building the ground ({terrain.Building} left)";
        if (!world.Track.Streamed || world.Track.Reading > 0)
            return world.Track.Reading > 0 ? $"Loading track ({world.Track.Reading} tiles)" : "Loading track";
        if (!world.Roads.Streamed || world.Roads.Reading > 0)
            return world.Roads.Reading > 0 ? $"Loading roads ({world.Roads.Reading} tiles)" : "Loading roads";
        return "Ready";
    }
}
