using Brutal.ImGuiApi;

namespace Highball.Screens;

/// A list's columns each as wide as the widest of its header and its cells (their text), and the list as wide as its columns (their
/// cells' padding, its scrollbar).
internal static class FitColumns
{
    public static (float[] Widths, float Total) Of(IReadOnlyList<string> heads, IEnumerable<IReadOnlyList<string>> rows)
    {
        var widths = heads.Select(h => ImGui.CalcTextSize(h).X).ToArray();
        foreach (var row in rows)
            for (var k = 0; k < Math.Min(row.Count, widths.Length); k++)
                widths[k] = Math.Max(widths[k], ImGui.CalcTextSize(row[k]).X);
        var style = ImGui.GetStyle();
        return (widths, widths.Sum() + widths.Length * (style.CellPadding.X * 2f + 1f) + style.ScrollbarSize + 2f);
    }
}
