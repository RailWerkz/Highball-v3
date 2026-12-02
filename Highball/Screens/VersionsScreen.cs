using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The game's releases (Versions.History), newest first, down a panel in the middle of the page: each month under its name, each release
/// its build with its date and author, then what changed, a line each (wrapped to the panel), room all round inside it. Scrolled with the
/// mouse wheel, up and down, or its scroll bar dragged.
public sealed class VersionsScreen : MenuScreen
{
    private enum Kind { Month, Release, Change, Gap }

    /// The lines laid out for so wide (laid out again only if it's another width), how far down they're scrolled, and where the scroll
    /// bar's thumb is held while it's dragged.
    private (Kind Kind, string Text, string Right)[] _lines = [];
    private float _laidFor = -1f, _scroll;
    private float? _grab;

    private const float Step = 90f;

    protected override string Title => "Versions";

    public override void Update(float dt)
    {
        base.Update(dt);
        if (Keyboard.Pressed(ImGuiKey.DownArrow, true))
            _scroll += S(Step);
        if (Keyboard.Pressed(ImGuiKey.UpArrow, true))
            _scroll -= S(Step);
    }

    private static float Height(Kind kind) => kind switch
    {
        Kind.Month => S(40f),
        Kind.Release => S(34f),
        Kind.Change => S(24f),
        _ => S(18f),
    };

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max)
    {
        // (The panel in the middle; inside it, room all round, the lines down its left and the scroll bar in the room on its right.)
        var width = MathF.Min(S(1000f), max.X - min.X);
        var (panelMin, panelMax) = (new float2((min.X + max.X - width) * 0.5f, min.Y), new float2((min.X + max.X + width) * 0.5f, max.Y));
        Frame.Panel(draw, panelMin, panelMax);
        var pad = S(32f);
        var (innerMin, innerMax) = (panelMin + new float2(pad, pad), panelMax - new float2(pad, pad));
        if (_laidFor != innerMax.X - innerMin.X)
            (_lines, _laidFor) = (Lay(innerMax.X - innerMin.X), innerMax.X - innerMin.X);

        if (Frame.Over(panelMin, panelMax))
            _scroll -= ImGui.GetIO().MouseWheel * S(Step);
        var view = innerMax.Y - innerMin.Y;
        var total = _lines.Sum(l => Height(l.Kind));
        _scroll = Math.Clamp(_scroll, 0f, MathF.Max(0f, total - view));
        var barX = panelMax.X - pad * 0.5f;
        Frame.ScrollBar(draw, new float2(barX - S(3f), innerMin.Y), new float2(barX + S(3f), innerMax.Y), ref _scroll, total, view, ref _grab);

        draw.PushClipRect(new float2(panelMin.X, innerMin.Y), new float2(innerMax.X, innerMax.Y), true);
        var (left, right) = (innerMin.X, innerMax.X);
        var y = innerMin.Y - _scroll;
        foreach (var (kind, text, rightText) in _lines)
        {
            var height = Height(kind);
            if (y + height > innerMin.Y && y < innerMax.Y)
            {
                if (kind == Kind.Month)
                {
                    var size = Frame.CapsSize(Frame.SmallSize, text);
                    Frame.Caps(draw, Frame.SmallSize, new float2(left, y + (height - size.Y) * 0.5f), Frame.Bar, text);
                }
                else if (kind == Kind.Release)
                {
                    var size = Canvas.TextSize(Frame.Font, Frame.TextSize, text);
                    var at = y + (height - size.Y) * 0.5f;
                    Canvas.Text(draw, Frame.Font, Frame.TextSize, new float2(left, at), Rgba.White, text);
                    var note = Frame.CapsSize(Frame.SmallSize, rightText);
                    Frame.Caps(draw, Frame.SmallSize, new float2(right, y + (height - note.Y) * 0.5f), Frame.Dim, rightText, Align.Right);
                }
                else if (kind == Kind.Change)
                {
                    var size = Canvas.TextSize(Frame.Font, Frame.SmallSize, text);
                    Canvas.Text(draw, Frame.Font, Frame.SmallSize, new float2(left + S(20f), y + (height - size.Y) * 0.5f), Frame.Words, text);
                }
            }

            y += height;
        }

        draw.PopClipRect();
    }

    /// Every release's lines, its month's name before the first of each month (a gap before it but the first), its changes wrapped to so
    /// wide (a dash before each), a gap after it.
    private static (Kind, string, string)[] Lay(float width)
    {
        var lines = new List<(Kind, string, string)>();
        (int, int)? month = null;
        foreach (var release in Versions.History)
        {
            if (month != (release.Date.Year, release.Date.Month))
            {
                if (month is not null)
                    lines.Add((Kind.Gap, "", ""));
                month = (release.Date.Year, release.Date.Month);
                lines.Add((Kind.Month, release.Date.ToString("MMMM yyyy", CultureInfo.InvariantCulture), ""));
            }

            lines.Add((Kind.Release, release.Build, $"{release.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}  {release.Author}"));
            foreach (var change in release.Changes)
            {
                var first = true;
                foreach (var line in Wrap(change, width - S(48f)))
                {
                    lines.Add((Kind.Change, (first ? "- " : "  ") + line, ""));
                    first = false;
                }
            }

            lines.Add((Kind.Gap, "", ""));
        }

        return [.. lines];
    }

    /// Text broken into lines no wider than given, at its spaces (a word wider than that on a line of its own).
    private static IEnumerable<string> Wrap(string text, float width)
    {
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var tried = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && Canvas.TextSize(Frame.Font, Frame.SmallSize, tried).X > width)
            {
                yield return line;
                line = word;
            }
            else
                line = tried;
        }

        if (line.Length > 0)
            yield return line;
    }
}
