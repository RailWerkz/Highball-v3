using Brutal.ImGuiApi;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The credits (Content/Menu/Credits.txt: "## " a large line, "# " a section's heading, an empty line a gap, "//" a note left out,
/// anything else a line as it's written), rolling up the middle of the page over the pictures from its foot (each line shadowed), and
/// round again once they've all gone past its top. The mouse wheel, or up and down, moves them back or on, and they roll on from there.
public sealed class CreditsScreen : MenuScreen
{
    private enum Kind { Line, Heading, Large, Gap }

    private readonly (Kind Kind, string Text)[] _lines = Read();

    /// How far they've rolled up past the panel's foot.
    private float _rolled;

    /// How fast they roll (unscaled), and how far a step of the wheel or an arrow moves them.
    private const float Speed = 45f, Step = 90f;

    protected override string Title => "Credits";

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
        _rolled += S(Speed) * dt;
        if (Keyboard.Pressed(ImGuiKey.DownArrow, true))
            _rolled += S(Step);
        if (Keyboard.Pressed(ImGuiKey.UpArrow, true))
            _rolled -= S(Step);
    }

    /// How tall a line of a kind is.
    private static float Height(Kind kind) => kind switch
    {
        Kind.Large => S(64f),
        Kind.Heading => S(44f),
        _ => S(28f),
    };

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        var width = MathF.Min(S(900f), max.X - min.X);
        var (left, right) = ((min.X + max.X - width) * 0.5f, (min.X + max.X + width) * 0.5f);
        var (panelMin, panelMax) = (new float2(left, min.Y), new float2(right, max.Y));
        if (Frame.Over(min, max))
            _rolled -= ImGui.GetIO().MouseWheel * S(Step);

        // (Round again once the last has gone past the top; back before the first, round to the end.)
        var total = _lines.Sum(l => Height(l.Kind));
        var round = total + (max.Y - min.Y);
        _rolled = round > 0f ? (_rolled % round + round) % round : 0f;

        draw.PushClipRect(panelMin, panelMax, true);
        var middle = (left + right) * 0.5f;
        var y = max.Y - _rolled;
        foreach (var (kind, text) in _lines)
        {
            var height = Height(kind);
            if (y + height > min.Y && y < max.Y)
                switch (kind)
                {
                    case Kind.Large:
                    {
                        var size = Canvas.TextSize(Heavy, S(44f), text.ToUpperInvariant());
                        Canvas.Shadowed(draw, Heavy, S(44f), new float2(middle - size.X * 0.5f, y + height - size.Y - S(8f)), Frame.Words, text.ToUpperInvariant(), 2f, 0.7f);
                        break;
                    }
                    case Kind.Heading:
                    {
                        var size = Frame.CapsSize(Frame.SmallSize, text);
                        Canvas.Shadowed(draw, Frame.Font, Frame.SmallSize, new float2(middle - size.X * 0.5f, y + height - size.Y - S(4f)), Frame.Bar, text.ToUpperInvariant(), 2f, 0.7f);
                        break;
                    }
                    case Kind.Line:
                    {
                        var size = Canvas.TextSize(Frame.Font, Frame.TextSize, text);
                        Canvas.Shadowed(draw, Frame.Font, Frame.TextSize, new float2(middle - size.X * 0.5f, y + (height - size.Y) * 0.5f), Frame.Words, text, 2f, 0.7f);
                        break;
                    }
                }

            y += height;
        }

        draw.PopClipRect();
    }
}
