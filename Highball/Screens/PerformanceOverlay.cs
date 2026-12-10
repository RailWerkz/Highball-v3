using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;
using Row = Highball.Screens.OverlayCard.Row;

namespace Highball.Screens;

/// Developer > Performance in a game: how it's running, on a card in the top right corner (OverlayCard), as the hardware card is in the top left. Graphics:
/// the anti-aliasing running (and its upscaling step) and frame generation, where the GPU runs it. Performance: the frame rate (over
/// the last second; the frames shown, drawn and generated, where frames can be) and its 1% low (the slowest hundredth of the last
/// thousand frames), what a frame costs the GPU and the CPU. Hardware: the GPU, its memory and the game's. The GPU's frame: how its
/// time splits between the parts that cost most (Game.GpuPasses), as a bar and each in figures. Figures coloured from green to red by
/// how near they are to holding the game back (the frame rate against the monitor's refresh, the frame costs against a refresh's
/// time, the memory against how much there is). The same rows whatever's running, so it holds still. Read twice a second.
public sealed class PerformanceOverlay
{
    private bool _shown;

    /// The last frames' times (milliseconds), oldest overwritten first, and how many there are.
    private readonly float[] _frames = new float[1000];
    private readonly float[] _sorted = new float[1000];
    private int _at, _count;

    private Row[] _rows = [];
    private float _width;
    private double _readAt;

    /// How many of the frame's parts are shown (those that cost the GPU most), and those last read with what the whole frame cost.
    private const int CostliestShown = 6;
    private (string Name, float Milliseconds)[] _costliest = [];
    private float _gpu;

    private const double Gigabyte = 1024.0 * 1024.0 * 1024.0;

    /// Shown or put away (from the menu bar's Developer menu); shown, its figures read at once.
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            (_shown, _readAt) = (value, 0.0);
            Sfx.Toggle();
        }
    }

    /// Once a frame: the frame's time kept; twice a second, shown, its figures read.
    public void Update()
    {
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
        float? Rate(float fps) => OverlayCard.Scale(fps, refresh * 0.95f, refresh * 0.5f);

        // (The frame rate over the last second's frames; the 1% low from the slowest hundredth of all those kept.)
        var (frames, spent) = (0, 0f);
        while (frames < _count && spent < 1000f)
            spent += _frames[(_at - 1 - frames++ + _frames.Length) % _frames.Length];
        var fps = spent > 0f ? frames * 1000f / spent : 0f;
        Array.Copy(_frames, _sorted, _count);
        Array.Sort(_sorted, 0, _count);
        var slowest = _sorted[Math.Clamp((int)Math.Ceiling(_count * 0.99) - 1, 0, _count - 1)];
        var low = slowest > 0f ? 1000f / slowest : 0f;

        var generation = FrameGeneration.Any;
        var shown = fps * FrameGeneration.Presented();
        var (used, available) = Gpu.VideoMemory();
        var ram = Environment.WorkingSet;
        var installed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        (_gpu, _costliest) = (Game.Instance.GpuMs, [.. Game.Instance.GpuPasses.OrderByDescending(p => p.Milliseconds).Take(CostliestShown)]);
        var cpu = Game.Instance.CpuMs;

        var rows = new List<Row> { Row.Heading("GRAPHICS"), new("ANTI-ALIASING", AntiAliasingRunning()) };
        if (generation)
            rows.Add(new("FRAME GEN", FrameGeneration.Generating ? FrameGeneration.Names[FrameGeneration.Mode] : "OFF"));
        rows.Add(Row.Heading("PERFORMANCE"));
        rows.Add(new("FPS", string.Create(c, $"{fps:0}"), Rate(fps)));
        if (generation)
            rows.Add(FrameGeneration.Generating && shown > fps ? new("FINAL FPS", string.Create(c, $"{shown:0}"), Rate(shown)) : new("FINAL FPS", "—"));
        rows.Add(new("1% LOW", string.Create(c, $"{low:0}"), OverlayCard.Scale(low, refresh * 0.8f, refresh * 0.4f)));
        rows.Add(new("GPU TIME", string.Create(c, $"{_gpu:0.0} ms"), OverlayCard.Scale(_gpu, budget * 0.6f, budget)));
        rows.Add(new("CPU TIME", string.Create(c, $"{cpu:0.0} ms"), OverlayCard.Scale(cpu, budget * 0.6f, budget)));
        rows.Add(Row.Heading("HARDWARE"));
        rows.Add(new("GPU", Gpu.Name));
        rows.Add(new("VRAM", string.Create(c, $"{used / Gigabyte:0.0} / {available / Gigabyte:0.0} GB"),
            available > 0 ? OverlayCard.Scale((float)used / available, 0.7f, 0.95f) : null));
        rows.Add(new("RAM", string.Create(c, $"{ram / Gigabyte:0.0} GB"), installed > 0 ? OverlayCard.Scale((float)ram / installed, 0.5f, 0.85f) : null));
        rows.Add(Row.Heading("GPU FRAME"));
        rows.Add(Row.Drawn(10f, DrawShares));
        for (var k = 0; k < _costliest.Length; k++)
            rows.Add(new(_costliest[k].Name.ToUpperInvariant(), string.Create(c, $"{_costliest[k].Milliseconds:0.00} ms"),
                Swatch: OverlayCard.Swatches[k % OverlayCard.Swatches.Length]));
        _rows = [.. rows];
    }

    /// The anti-aliasing the world's running with (its fallback, where the setting's can't run here), and its upscaling step where it
    /// builds the picture over frames.
    private static string AntiAliasingRunning() => World.AntiAliasing.Temporal
        ? $"{World.AntiAliasing.Names[World.AntiAliasing.Mode]} {World.AntiAliasing.Steps[World.AntiAliasing.Step]}"
        : World.AntiAliasing.Names[World.AntiAliasing.Mode];

    /// The GPU's frame as a bar: each of its costliest parts its share, in its swatch's colour, the rest of the frame left dark.
    private void DrawShares(ImDrawListPtr draw, float2 min, float2 max)
    {
        draw.AddRectFilled(min, max, Rgba.Hex(0x101114, 0.6f), S(2f));
        if (_gpu <= 0f)
            return;
        var x = min.X;
        for (var k = 0; k < _costliest.Length; k++)
        {
            var to = MathF.Min(x + (max.X - min.X) * MathF.Min(_costliest[k].Milliseconds / _gpu, 1f), max.X);
            if (to > x + 1f)
                draw.AddRectFilled(new float2(x, min.Y), new float2(to - 1f, max.Y), OverlayCard.Swatches[k % OverlayCard.Swatches.Length], S(1.5f));
            x = to;
        }
    }

    /// The card in the top right corner of a view so big, slid in from the right as it's shown and back out as it's put away.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        var slid = _slide.Update(_shown);
        if (_slide.Seen)
            _bottom = OverlayCard.Draw(draw, _rows, size, right: true, ref _width, slid);
    }

    /// How far down the screen the card reaches all the way in, while it's on (0 off): what's put below it keeps clear of it.
    public float Bottom => _shown ? _bottom : 0f;
    private float _bottom;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
}
