using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F12 in a game: how it's running, as text down the top right corner: the frame rate (over the last second) and its 1% low (the
/// slowest hundredth of the last thousand frames), the GPU and the API it's driven through, the GPU's memory and the game's, and what a
/// frame costs the GPU and the CPU. Each figure coloured from green to red by how near it is to holding the game back (the frame
/// rate against the monitor's refresh, the frame costs against a refresh's time, the memory against how much there is). Read twice a
/// second, so it can be read. While it's shown, Page Up and Page Down step through the anti-aliasing runs to compare (Runs), the one
/// on shown at the top.
public sealed class PerformanceOverlay
{
    private bool _shown;

    /// The last frames' times (milliseconds), oldest overwritten first, and how many there are.
    private readonly float[] _frames = new float[1000];
    private readonly float[] _sorted = new float[1000];
    private int _at, _count;

    /// What's shown (each row's name, its figure, and how bad it is: 0 good to 1 bad, none for one that's neither), and when it's next
    /// read.
    private (string Name, string Value, float? Bad)[] _rows = [];
    private double _readAt;

    /// The runs to compare, in order: each one's name, the Anti-aliasing setting and the Upscaling step (World.Upscaling).
    private static readonly (string Name, int Mode, int Step)[] Runs =
    [
        ("1", World.Upscaling.Taa, 0), ("2", World.Upscaling.Dlss, 0), ("3a", World.Upscaling.Dlss, 1), ("3b", World.Upscaling.Dlss, 3),
        ("4", World.Upscaling.Fsr, 0), ("5a", World.Upscaling.Fsr, 1), ("5b", World.Upscaling.Fsr, 3), ("6", World.Upscaling.Off, 0),
    ];

    private int _run = -1;

    private static readonly Rgba Good = Rgba.Hex(0x3DDC97), Middling = Rgba.Hex(0xFFD23F), Bad = Rgba.Hex(0xFF5A5F);
    private const double Gigabyte = 1024.0 * 1024.0 * 1024.0;

    /// Once a frame: F4 shows or hides it; the frame's time kept; twice a second, shown, its figures read.
    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F12, false))
            (_shown, _readAt) = (!_shown, 0.0);
        // (Shown the first time in this game: the first run set. Then each page key a step.)
        var step = !_shown ? 0 : _run < 0 ? 1 : ImGui.IsKeyPressed(ImGuiKey.PageDown, false) ? 1 : ImGui.IsKeyPressed(ImGuiKey.PageUp, false) ? -1 : 0;
        if (step != 0)
        {
            _run = _run < 0 ? 0 : (_run + step + Runs.Length) % Runs.Length;
            var s = RailWerkz.Core.Settings.Settings.Current;
            (s.AntiAliasing, s.Upscaling, _readAt) = (Runs[_run].Mode, Runs[_run].Step, 0.0);
        }
        _frames[_at] = ImGui.GetIO().DeltaTime * 1000f;
        _at = (_at + 1) % _frames.Length;
        _count = Math.Min(_count + 1, _frames.Length);
        if (!_shown || ImGui.GetTime() < _readAt)
            return;
        _readAt = ImGui.GetTime() + 0.5;
        Read();
    }

    private void Read()
    {
        var c = CultureInfo.InvariantCulture;
        var refresh = (float)Game.Instance.RefreshRate;
        var budget = 1000f / refresh;

        // (The frame rate over the last second's frames; the 1% low from the slowest hundredth of all those kept.)
        var (frames, spent) = (0, 0f);
        while (frames < _count && spent < 1000f)
            spent += _frames[(_at - 1 - frames++ + _frames.Length) % _frames.Length];
        var fps = spent > 0f ? frames * 1000f / spent : 0f;
        Array.Copy(_frames, _sorted, _count);
        Array.Sort(_sorted, 0, _count);
        var slowest = _sorted[Math.Clamp((int)Math.Ceiling(_count * 0.99) - 1, 0, _count - 1)];
        var low = slowest > 0f ? 1000f / slowest : 0f;

        var (used, available) = Gpu.VideoMemory();
        var ram = Environment.WorkingSet;
        var installed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var (gpu, cpu) = (Game.Instance.GpuMs, Game.Instance.CpuMs);
        var run = _run >= 0 ? $"{Runs[_run].Name} " : "";
        _rows =
        [
            ("RUN", World.Upscaling.Mode == World.Upscaling.Off ? $"{run}OFF" : $"{run}{World.Upscaling.Names[World.Upscaling.Mode]} {World.Upscaling.Steps[World.Upscaling.Step]}", null),
            ("FPS", string.Create(c, $"{fps:0}"), Scale(fps, refresh * 0.95f, refresh * 0.5f)),
            ("1% LOW", string.Create(c, $"{low:0}"), Scale(low, refresh * 0.8f, refresh * 0.4f)),
            ("GPU", Gpu.Name, null),
            ("API", $"Vulkan {Gpu.ApiVersion}", null),
            ("VRAM", string.Create(c, $"{used / Gigabyte:0.0} / {available / Gigabyte:0.0} GB"), available > 0 ? Scale((float)used / available, 0.7f, 0.95f) : null),
            ("RAM", string.Create(c, $"{ram / Gigabyte:0.0} GB"), installed > 0 ? Scale((float)ram / installed, 0.5f, 0.85f) : null),
            ("GPU TIME", string.Create(c, $"{gpu:0.0} ms"), Scale(gpu, budget * 0.6f, budget)),
            ("CPU TIME", string.Create(c, $"{cpu:0.0} ms"), Scale(cpu, budget * 0.6f, budget)),
        ];
    }

    /// How far a figure's gone from good to bad (0 at good or better, 1 at bad or worse; either way round).
    private static float Scale(float value, float good, float bad) => Math.Clamp((value - good) / (bad - good), 0f, 1f);

    /// Shown: its rows down the top right corner of a view so big, each name dim on the left, its figure coloured on the right; a
    /// shadow under each so it reads over the sky or the ground.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        if (!_shown || _rows.Length == 0)
            return;
        var (font, height, line) = (MonoBold, S(15f), S(20f));
        var names = _rows.Max(r => Canvas.TextSize(font, height, r.Name).X);
        var values = _rows.Max(r => Canvas.TextSize(font, height, r.Value).X);
        var right = size.X - S(24f);
        var left = right - values - S(18f) - names;
        var shadow = new float2(S(1.5f), S(1.5f));
        var shade = new Rgba(0f, 0f, 0f, 0.75f);
        for (var k = 0; k < _rows.Length; k++)
        {
            var (name, value, bad) = _rows[k];
            var y = S(20f) + k * line;
            var colour = bad is { } t ? t < 0.5f ? Rgba.Mix(Good, Middling, t * 2f) : Rgba.Mix(Middling, Bad, t * 2f - 1f) : Text;
            Canvas.Text(draw, font, height, new float2(left, y) + shadow, shade, name);
            Canvas.Text(draw, font, height, new float2(right, y) + shadow, shade, value, Align.Right);
            Canvas.Text(draw, font, height, new float2(left, y), TextDim, name);
            Canvas.Text(draw, font, height, new float2(right, y), colour, value, Align.Right);
        }
    }
}
