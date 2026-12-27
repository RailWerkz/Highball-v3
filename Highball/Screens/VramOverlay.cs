using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;
using Row = Highball.Screens.OverlayCard.Row;

namespace Highball.Screens;

/// Developer > VRAM in a game: what's in the GPU's memory, on a card in the bottom right corner (OverlayCard). How much the game has of
/// what the driver says it can (coloured from green to red as it nears it); how much of that's in use, and how much is held for what's
/// loaded next, nothing using it (memory's taken from the driver in blocks, and one's given back only once it's all empty: so what a
/// setting frees shows here first, and may not in the total). Then what's in use by what it's for (MemoryUse, by its names), as a bar and
/// each in figures, the most first. Read every two seconds, on a worker.
public sealed class VramOverlay
{
    /// What each part's allocations' names start with (the first that fits; none: Other).
    private static readonly (string Part, string[] Names)[] Parts =
    [
        ("PAINTED GROUND", ["terrain.cover.paint"]),
        ("SATELLITE PHOTOS", ["terrain.imagery"]),
        ("TERRAIN SHAPE", ["terrain.mesh", "terrain.indices", "terrain.cover", "horizon."]),
        ("TERRAIN TEXTURES", ["terrain.", "ground."]),
        ("TREES AND GRASS", ["plant.", "vegetation.", "impostor."]),
        ("TRACK AND ROADS", ["track.", "material"]),
        ("TRAINS AND VEHICLES", ["vehicles.", "live."]),
        ("BUILDINGS AND SIGNALS", ["models.", "objects."]),
        ("SHADOWS", ["world.shadows", "shadows."]),
        ("SKY, WEATHER, WATER", ["Sky/", "sky.", "clouds.", "snow.", "water.", "particles.", "air."]),
        ("SCREEN AND EFFECTS", ["world.", "post.", "gtao", "smoke.", "outline.", "frame.", "lights."]),
    ];

    private const string Other = "OTHER", Driver = "DLSS AND DRIVER";
    private const double Gigabyte = 1024.0 * 1024.0 * 1024.0, Megabyte = 1024.0 * 1024.0;

    private bool _shown;
    private double _readAt;
    private Task<MemoryUse.Report?>? _reading;
    private Row[] _rows = [];
    private (string Part, long Bytes)[] _parts = [];
    private long _all;
    private float _width;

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

    /// Once a frame: shown, its figures read again every two seconds.
    public void Update()
    {
        if (_reading is { IsCompleted: true } done)
        {
            _reading = null;
            if (done.Exception is { } failed)
                Log.Warn($"VRAM: {failed.InnerException?.Message}");
            else if (done.Result is { } report)
                Fill(report);
        }

        if (!_shown || _reading is not null || ImGui.GetTime() < _readAt)
            return;
        _readAt = ImGui.GetTime() + 2.0;
        _reading = Task.Run(MemoryUse.Read);
    }

    private static string PartOf(string name)
    {
        foreach (var (part, names) in Parts)
            foreach (var start in names)
                if (name.StartsWith(start, StringComparison.Ordinal))
                    return part;
        return Other;
    }

    private void Fill(MemoryUse.Report report)
    {
        var c = CultureInfo.InvariantCulture;
        var (total, available) = Gpu.VideoMemory();
        var sums = new Dictionary<string, long>();
        foreach (var part in report.Parts)
            sums[PartOf(part.Name)] = sums.GetValueOrDefault(PartOf(part.Name)) + part.Bytes;
        // (What the driver has for the game past what it asked for itself: DLSS and frame generation's own, the window's pictures, shaders.)
        sums[Driver] = Math.Max(total - report.Held, 0);
        (_parts, _all) = ([.. sums.Where(s => s.Value >= Megabyte).OrderByDescending(s => s.Value).Select(s => (s.Key, s.Value))], Math.Max(total, report.Held));

        string Size(long bytes) => bytes >= Gigabyte ? string.Create(c, $"{bytes / Gigabyte:0.00} GB") : string.Create(c, $"{bytes / Megabyte:0} MB");
        var rows = new List<Row>
        {
            Row.Heading("VRAM"),
            new("TOTAL", string.Create(c, $"{total / Gigabyte:0.0} / {available / Gigabyte:0.0} GB"), available > 0 ? OverlayCard.Scale((float)total / available, 0.7f, 0.95f) : null),
            new("IN USE", Size(Math.Max(total - report.Unused, 0))),
            new("HELD, NOT IN USE", Size(report.Unused)),
            Row.Heading("IN USE BY"),
            Row.Drawn(10f, DrawShares),
        };
        for (var k = 0; k < _parts.Length; k++)
            rows.Add(new(_parts[k].Part, Size(_parts[k].Bytes), Swatch: Colour(k)));
        _rows = [.. rows];
    }

    private static Rgba Colour(int part) => part < OverlayCard.Swatches.Length ? OverlayCard.Swatches[part] : TextFaint;

    /// The total as a bar: each part its share, in its swatch's colour; what's held and not in use left dark.
    private void DrawShares(ImDrawListPtr draw, float2 min, float2 max)
    {
        draw.AddRectFilled(min, max, Rgba.Hex(0x101114, 0.6f), S(2f));
        if (_all <= 0)
            return;
        var x = min.X;
        for (var k = 0; k < _parts.Length; k++)
        {
            var to = MathF.Min(x + (max.X - min.X) * _parts[k].Bytes / _all, max.X);
            if (to > x + 1f)
                draw.AddRectFilled(new float2(x, min.Y), new float2(to - 1f, max.Y), Colour(k), S(1.5f));
            x = to;
        }
    }

    /// The card in the bottom right corner of a view so big, slid in from the right as it's shown and back out as it's put away.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        var slid = _slide.Update(_shown);
        if (_slide.Seen)
            _top = OverlayCard.Draw(draw, _rows, size, right: true, ref _width, slid, bottom: true);
    }

    /// How far down the screen the card's top is, while it's on (off: past any screen): what's put above it keeps clear of it.
    public float Top => _shown && _rows.Length > 0 ? _top : float.MaxValue;
    private float _top = float.MaxValue;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
}
