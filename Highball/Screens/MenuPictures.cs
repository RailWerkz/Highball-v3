using Brutal.ImGuiApi;
using Highball.App;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using RailWerkz.Vulkan;

namespace Highball.Screens;

/// The menus' pictures: whatever images are in Content/Menu/Images (but the splash), in a shuffled order (dealt again each time round, so pictures
/// added or taken away show from the next round), each held a while drifting slowly closer, then crossfaded into the next. The next
/// is read off the main thread while one shows; only the one showing (and the one fading out) are on the GPU, and none once the
/// menus are left (Release).
public static class MenuPictures
{
    /// How long a picture shows, and how long it takes to fade in over the one before.
    private const double Hold = 8.0, Fade = 1.5;

    /// How much closer a picture drifts while it shows.
    private const float Zoom = 0.08f;

    private sealed record Shown(Texture2D Texture, ImTextureRef Ref, float Aspect, double Since, float2 Drift);

    private static Shown? _current, _previous;
    private static Task<(string File, ModelTextures.Pixels Pixels)>? _next;
    private static readonly Queue<string> Order = new();
    private static string? _currentFile;

    private static readonly string[] Kinds = [".png", ".jpg", ".jpeg"];

    /// The ways a picture drifts as it closes in (across, or up or down a little, or both).
    private static readonly float2[] Drifts = [new(-0.6f, 0f), new(0.6f, 0f), new(0f, -0.6f), new(0.5f, 0.4f), new(-0.5f, 0.4f), new(0f, 0f)];

    private static void ReadNext()
    {
        if (Order.Count == 0)
        {
            var folder = ContentPath.Get(Path.Combine("Menu", "Images"));
            var files = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).Where(f => Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())
                    && !Path.GetFileName(f).Equals("Splash.png", StringComparison.OrdinalIgnoreCase)).ToArray()
                : [];
            // (One picture shows on its own; it isn't faded into itself.)
            if (files.Length == 0 || (files.Length == 1 && _currentFile == files[0]))
                return;
            Random.Shared.Shuffle(files);
            // (Not the one showing straight after itself, round the turn of a deal.)
            if (files.Length > 1 && files[0] == _currentFile)
                (files[0], files[^1]) = (files[^1], files[0]);
            foreach (var file in files)
                Order.Enqueue(file);
        }

        var next = Order.Dequeue();
        _next = Task.Run(() => (next, ModelTextures.Decode(next)));
    }

    /// The menus' backdrop: the pictures across a screen so big, darkened a little for what's drawn over them to read; opacity: how much
    /// of it shows (fading out over what's under it).
    public static void Backdrop(ImDrawListPtr draw, float2 size, float opacity = 1f)
    {
        Draw(draw, new float2(0f, 0f), size, opacity);
        draw.AddRectFilled(new float2(0f, 0f), size, Rgba.Black.WithAlpha(0.35f * opacity));
    }

    /// The pictures drawn in a pane (black under them, and while none is in): each covering it, cropped to its shape.
    private static void Draw(ImDrawListPtr draw, float2 min, float2 max, float opacity)
    {
        var now = Tween.Now;
        if (_next is null)
            ReadNext();
        if (_next is { IsCompleted: true } read && (_current is null || now - _current.Since >= Hold))
        {
            _next = null;
            var (file, pixels) = read.Result;
            if (pixels.Image)
            {
                Free(_previous);
                _previous = _current;
                var texture = Texture2D.FromPixels(pixels.Width, pixels.Height, pixels.Rgba, false, true, name: Path.GetFileName(file));
                _current = new Shown(texture, Game.Instance.AddTexture(texture), (float)pixels.Width / pixels.Height, now,
                    Drifts[Random.Shared.Next(Drifts.Length)]);
                _currentFile = file;
            }
        }

        if (_previous is not null && _current is not null && now - _current.Since >= Fade)
        {
            Free(_previous);
            _previous = null;
        }

        draw.AddRectFilled(min, max, Rgba.Black.WithAlpha(opacity));
        if (_previous is not null)
            Picture(draw, _previous, min, max, opacity, now);
        if (_current is not null)
            Picture(draw, _current, min, max, (float)Math.Clamp((now - _current.Since) / Fade, 0.0, 1.0) * opacity, now);
    }

    private static void Picture(ImDrawListPtr draw, Shown shown, float2 min, float2 max, float alpha, double now)
    {
        var box = (max.X - min.X) / MathF.Max(1f, max.Y - min.Y);
        var size = shown.Aspect > box ? new float2(box / shown.Aspect, 1f) : new float2(1f, shown.Aspect / box);
        // (With reduced motion, held still where it'd be halfway: a little closer, in the middle.)
        var t = Tween.ReduceMotion ? 0.5f : (float)Math.Clamp((now - shown.Since) / (Hold + Fade * 2.0), 0.0, 1.0);
        size /= 1f + Zoom * t;
        var room = new float2(1f - size.X, 1f - size.Y);
        var at = new float2(room.X * (0.5f + 0.5f * shown.Drift.X * (2f * t - 1f)), room.Y * (0.5f + 0.5f * shown.Drift.Y * (2f * t - 1f)));
        draw.AddImage(shown.Ref, min, max, at, at + size, Rgba.White.WithAlpha(alpha));
    }

    private static void Free(Shown? shown)
    {
        if (shown is null)
            return;
        Game.Instance.RemoveTexture(shown.Ref);
        Gpu.Defer(shown.Texture.Dispose);
    }

    /// The pictures taken off the GPU (the menus left for a game, the editor or the model viewer); they start again where they were
    /// when a menu's next drawn.
    public static void Release()
    {
        Free(_previous);
        Free(_current);
        _previous = _current = null;
        _next = null;
        _currentFile = null;
    }
}
