using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// View > Frame Statistics: how long frames take (on average, the slowest of them, and the last few seconds' as a graph; the CPU's and
/// GPU's shares) and how much the world drew (its draws and triangles in view and into the sun's shadows too). View > GPU Timings: what
/// each part of the frame costs the GPU.
public sealed partial class EditorScreen
{
    private bool _showFrameStats, _showGpuTimings;

    /// The last frames' times, milliseconds, oldest overwritten first.
    private readonly float[] _frameTimes = new float[240];
    private int _frameAt;

    private void RecordFrameTime()
    {
        _frameTimes[_frameAt] = ImGui.GetIO().DeltaTime * 1000f;
        _frameAt = (_frameAt + 1) % _frameTimes.Length;
        World.Workers.Sample(Game.Instance.FrameCpuMs);
    }

    /// A row: its name dim on the left, its value on the right.
    private static void StatRow(string name, string value, float width)
    {
        // (ImGui reads its text as a format: a % kept as one.)
        ImGui.TextColored(TextDim.Float4, name.Replace("%", "%%"));
        ImGui.SameLine(width - ImGui.CalcTextSize(value).X);
        ImGui.TextColored(Text.Float4, value);
    }

    private void DrawFrameStatsWindow()
    {
        var width = S(300f);
        if (!BeginPanel("Frame Statistics", ref width, ref _showFrameStats))
        {
            ImGui.End();
            return;
        }

        var c = CultureInfo.InvariantCulture;
        var times = _frameTimes.Where(t => t > 0f).ToArray();
        var average = times.Length > 0 ? times.Average() : 0f;
        // (The slowest 1% of the frames kept: what's felt as stutter.)
        var worst = times.Length > 0 ? times.OrderByDescending(t => t).Take(Math.Max(1, times.Length / 100)).Average() : 0f;
        StatRow("FPS", string.Create(c, $"{(average > 0f ? 1000f / average : 0f):0}"), width);
        StatRow("Frame", string.Create(c, $"{average:0.00} ms"), width);
        StatRow("Slowest 1%", string.Create(c, $"{worst:0.00} ms"), width);
        StatRow("CPU", string.Create(c, $"{Game.Instance.CpuMs:0.00} ms"), width);
        StatRow("GPU", string.Create(c, $"{Game.Instance.GpuMs:0.00} ms"), width);

        // (The last frames, oldest on the left, against 0 to the slowest of them or 33 ms, whichever's more; 16.7 ms marked.)
        ImGui.Dummy(new float2(0f, S(4f)));
        var (min, size) = (ImGui.GetCursorScreenPos(), new float2(width, S(60f)));
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(min, min + size, Rgba.Hex(0x101114, 0.6f), S(3f));
        var top = MathF.Max(33.3f, times.Length > 0 ? times.Max() : 0f);
        var sixty = min.Y + size.Y * (1f - 16.7f / top);
        list.AddLine(new float2(min.X, sixty), new float2(min.X + size.X, sixty), Edge, 1f);
        float2? last = null;
        for (var k = 0; k < _frameTimes.Length; k++)
        {
            var t = _frameTimes[(_frameAt + k) % _frameTimes.Length];
            var at = new float2(min.X + size.X * k / (_frameTimes.Length - 1), min.Y + size.Y * (1f - MathF.Min(t / top, 1f)));
            if (last is { } p && t > 0f)
                list.AddLine(p, at, Accent, S(1.5f));
            last = at;
        }

        ImGui.Dummy(size);

        if (_world3D && _world.Terrain is { } terrain && _world.Renderer is { } renderer)
        {
            Section("Drawn");
            StatRow("Draw calls", renderer.ViewDrawn.Draws.ToString("N0", c), width);
            StatRow("Triangles", renderer.ViewDrawn.Triangles.ToString("N0", c), width);
            StatRow("Shadow draw calls", renderer.ShadowDrawn.Draws.ToString("N0", c), width);
            StatRow("Shadow triangles", renderer.ShadowDrawn.Triangles.ToString("N0", c), width);
            StatRow("Terrain patches", terrain.PatchesDrawn.ToString(c), width);
            StatRow("Track tiles", renderer.Track.TilesDrawn.ToString(c), width);
            StatRow("Tie cells", renderer.Track.CellsDrawn.ToString(c), width);
            StatRow("Ties with plates", renderer.Track.TiesNear.ToString(c), width);
            StatRow("Ties without", renderer.Track.TiesFar.ToString(c), width);
            StatRow("Lamps lit", renderer.LampsLit.ToString(c), width);
        }

        ImGui.End();
    }

    private void DrawGpuTimingsWindow()
    {
        var width = S(300f);
        if (!BeginPanel("GPU Timings", ref width, ref _showGpuTimings))
        {
            ImGui.End();
            return;
        }

        var c = CultureInfo.InvariantCulture;
        var passes = Game.Instance.GpuPasses;
        var total = Game.Instance.GpuMs;
        foreach (var (name, ms) in passes)
        {
            StatRow(name, string.Create(c, $"{ms:0.00} ms"), width);
            // (Its share of the whole frame, as a bar.)
            var (min, bar) = (ImGui.GetCursorScreenPos(), new float2(width, S(3f)));
            var list = ImGui.GetWindowDrawList();
            list.AddRectFilled(min, min + bar, Rgba.Hex(0x101114, 0.6f), S(1.5f));
            if (total > 0f)
                list.AddRectFilled(min, min + new float2(width * MathF.Min(ms / total, 1f), bar.Y), Accent, S(1.5f));
            ImGui.Dummy(bar);
        }

        Section("Frame");
        StatRow("Total", string.Create(c, $"{total:0.00} ms"), width);
        ImGui.End();
    }
}
