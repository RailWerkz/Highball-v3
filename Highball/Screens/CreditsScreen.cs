using Brutal.ImGuiApi;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The credits (Content/Menu/Credits.txt: "## " a large line, "# " a section's heading, an empty line a gap, "//" a note left out,
/// anything else a line as it's written), rolling up the page from its foot, and
/// round again once they've all gone past its top. The mouse wheel, or up and down, moves them back or on, and they roll on from there.
public sealed class CreditsScreen : MenuScreen
{
    private enum Kind { Line, Heading, Large, Gap }

    private readonly (Kind Kind, string Text)[] _lines = Read();

    /// How far they've rolled up past the panel's foot.
    private float _rolled;

    /// How fast they roll (at 1080 lines), and how far they're moved this frame by the arrows.
    private const float Speed = 45f;
    private float _by;

    protected override string Title => "Credits";
    protected override float Wide => 780f;

    private static (Kind, string)[] Read()
    {
        var file = ContentPath.Get(Path.Combine("Menu", "Credits.txt"));
        if (!File.Exists(file))
            return [];
        return [.. File.ReadAllLines(file).Where(l => !l.StartsWith("//", StringComparison.Ordinal)).Select(l =>
            l.StartsWith("## ", StringComparison.Ordinal) ? (Kind.Large, l[3..]) :
            l.StartsWith("# ", StringComparison.Ordinal) ? (Kind.Heading, l[2..]) :
            l.Trim().Length == 0 ? (Kind.Gap, "") : (Kind.Line, l.Trim()))];
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        _rolled += Speed * dt;
        _by = Moved() * 90f;
    }

    /// How tall a line of a kind is.
    private static float Height(Kind kind) => kind switch
    {
        Kind.Large => 90f,
        Kind.Heading => 40f,
        Kind.Gap => 34f,
        _ => 30f,
    };

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        var middle = (min.X + max.X) * 0.5f;
        MenuParts.Panel(draw, min, max);
        _rolled += _by;
        if (ImGui.IsMouseHoveringRect(min, max))
            _rolled -= ImGui.GetIO().MouseWheel * 90f;

        // (Round again once the last has gone past the top; back before the first, round to the end.)
        var round = _lines.Sum(l => Height(l.Kind)) + (max.Y - min.Y) / k;
        _rolled = (_rolled % round + round) % round;

        draw.PushClipRect(min + new float2(k, k), max - new float2(k, k), true);
        var y = max.Y - _rolled * k;
        foreach (var (kind, text) in _lines)
        {
            var height = Height(kind) * k;
            if (y + height > min.Y && y < max.Y)
            {
                var at = new float2(middle, y + height * 0.5f);
                if (kind == Kind.Large)
                    MenuParts.Heading(draw, text == "HIGHBALL" ? 76f : 40f, at, k, Text, text, Align.Center);
                else if (kind == Kind.Heading)
                    MenuParts.Heading(draw, 30f, at, k, Accent, text, Align.Center);
                else if (kind == Kind.Line)
                    MenuParts.Words(draw, 18f, at, k, Text, text, Align.Center);
            }

            y += height;
        }

        draw.PopClipRect();
    }
}
