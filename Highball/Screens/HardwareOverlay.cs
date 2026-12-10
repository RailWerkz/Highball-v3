using System.Globalization;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;
using Row = Highball.Screens.OverlayCard.Row;

namespace Highball.Screens;

/// Developer > Hardware in a game: the hardware, on a card in the top left corner (OverlayCard), as the performance card is in the top right, with nothing that one shows:
/// the CPU (its name, and how busy it is, all of it); the GPU's own sensors where it's NVIDIA's (GpuSensors: load, temperature, clock,
/// power, fan), coloured from green to red near their limits (its slowdown temperature, its power limit); and the frame time, the
/// last frame's and the last frames' as a line. Read twice a second; the line every frame.
public sealed class HardwareOverlay
{
    private bool _shown;
    private double _readAt;
    private Row[] _rows = [];
    private float _width;

    /// The last frames' times (milliseconds), oldest overwritten first, for the line.
    private readonly float[] _frames = new float[240];
    private int _at;

    /// The CPU's name (from Windows), and its times when last read (idle, and all: kernel time includes idle).
    private static readonly string CpuName = ReadCpuName();
    private ulong _idle, _total;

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
        if (!_shown || ImGui.GetTime() < _readAt)
            return;
        _readAt = ImGui.GetTime() + 0.5;
        Read();
    }

    private void Read()
    {
        var c = CultureInfo.InvariantCulture;
        var rows = new List<Row> { Row.Heading("CPU"), new("NAME", CpuName) };

        // (How busy the CPU's been since last read: of all its time, what wasn't idle.)
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user;
            if (_total > 0 && total > _total)
                rows.Add(new("LOAD", string.Create(c, $"{100.0 * (1.0 - (double)(idle - _idle) / (total - _total)):0} %")));
            (_idle, _total) = (idle, total);
        }

        if (GpuSensors.Read() is { } gpu)
        {
            rows.Add(Row.Heading("GPU"));
            if (gpu.Load >= 0)
                rows.Add(new("LOAD", string.Create(c, $"{gpu.Load} %")));
            if (gpu.Temperature >= 0)
                rows.Add(new("TEMP", string.Create(c, $"{gpu.Temperature} °C"),
                    gpu.SlowdownTemperature > 0 ? OverlayCard.Scale(gpu.Temperature, gpu.SlowdownTemperature - 25, gpu.SlowdownTemperature) : null));
            if (gpu.Clock >= 0)
                rows.Add(new("CLOCK", string.Create(c, $"{gpu.Clock} MHz")));
            if (gpu.Power >= 0f)
                rows.Add(new("POWER", gpu.PowerLimit > 0f ? string.Create(c, $"{gpu.Power:0} / {gpu.PowerLimit:0} W") : string.Create(c, $"{gpu.Power:0} W"),
                    gpu.PowerLimit > 0f ? OverlayCard.Scale(gpu.Power / gpu.PowerLimit, 0.85f, 1f) : null));
            if (gpu.Fan >= 0)
                rows.Add(new("FAN", string.Create(c, $"{gpu.Fan} %")));
        }

        var last = _frames[(_at - 1 + _frames.Length) % _frames.Length];
        rows.Add(Row.Heading("FRAME"));
        rows.Add(new("TIME", string.Create(c, $"{last:0.0} ms")));
        rows.Add(Row.Drawn(44f, DrawFrameTimes));
        _rows = [.. rows];
    }

    private static string ReadCpuName()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim() is { Length: > 0 } name ? name.ToUpperInvariant() : "UNKNOWN";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    /// The last frames' times as a line, oldest on the left, against the slowest of them or 33 ms, whichever's more (16.7 ms marked).
    private void DrawFrameTimes(ImDrawListPtr draw, float2 min, float2 max)
    {
        var (width, height) = (max.X - min.X, max.Y - min.Y);
        var ceiling = MathF.Max(_frames.Max(), 33.3f);
        float Y(float ms) => max.Y - height * MathF.Min(ms / ceiling, 1f);
        draw.AddRectFilled(min, max, Rgba.Hex(0x101114, 0.6f), S(3f));
        draw.AddLine(new float2(min.X, Y(16.7f)), new float2(max.X, Y(16.7f)), TextFaint, 1f);
        for (var k = 1; k < _frames.Length; k++)
        {
            var (a, b) = (_frames[(_at + k - 1) % _frames.Length], _frames[(_at + k) % _frames.Length]);
            var (x0, x1) = (min.X + width * (k - 1) / (_frames.Length - 1), min.X + width * k / (_frames.Length - 1));
            draw.AddLine(new float2(x0, Y(a)), new float2(x1, Y(b)), Accent, S(1.5f));
        }
    }

    /// The card in the top left corner of a view so big, slid in from the left as it's shown and back out as it's put away.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        var slid = _slide.Update(_shown);
        Bottom = _slide.Seen ? OverlayCard.Draw(draw, _rows, size, right: false, ref _width, slid) * slid : 0f;
    }

    /// How far down the screen the card reaches, as far as it's slid in (0 out of sight): what's put below it keeps clear of it.
    public float Bottom { get; private set; }

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
}
