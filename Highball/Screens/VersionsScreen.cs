using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The game's releases (Versions.History), newest first, down the page: each month under its name, each release its
/// build with its date and author, then what changed, a line each (wrapped). Scrolled with the mouse wheel, up and down, or its scroll bar.
public sealed class VersionsScreen : MenuScreen
{
    private enum Kind { Month, Release, First, More, Gap }

    /// The lines laid out at a size (laid out again only if it's another), and how far down each starts.
    private (Kind Kind, string Text, string Date, string Author)[] _lines = [];
    private float[] _tops = [];
    private float _laidFor = -1f, _by;

    protected override string Title => "Versions";
    protected override float Wide => 1100f;

    /// How tall a line of a kind is, and how wide what changed is written.
    private static float Height(Kind kind) => kind switch
    {
        Kind.Month => 54f,
        Kind.Release => 60f,
        Kind.First => 30f,
        Kind.More => 22f,
        _ => 26f,
    };

    private const float Across = 900f, TextHeight = 16f;

    public override void Update(float dt)
    {
        base.Update(dt);
        _by = Moved() * 90f + ((Keyboard.Pressed(ImGuiKey.PageDown, true) ? 1f : 0f) - (Keyboard.Pressed(ImGuiKey.PageUp, true) ? 1f : 0f)) * 700f;
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        MenuParts.Panel(draw, min, max);
        if (_laidFor != k)
        {
            (_lines, _laidFor) = (Lay(k), k);
            _tops = new float[_lines.Length + 1];
            _tops[0] = 28f;
            for (var i = 0; i < _lines.Length; i++)
                _tops[i + 1] = _tops[i] + Height(_lines[i].Kind);
        }

        if (MenuParts.Begin("##versions", min + new float2(k, k), max - new float2(k, k), k))
        {
            if (_by != 0f)
                ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + _by * k, 0f, ImGui.GetScrollMaxY()));
            var list = ImGui.GetWindowDrawList();
            var (from, down) = (ImGui.GetCursorScreenPos(), ImGui.GetScrollY() / k);
            var first = Array.BinarySearch(_tops, down) is var found && found >= 0 ? found : Math.Max(~found - 1, 0);
            var left = from.X + 40f * k;
            for (var i = first; i < _lines.Length && _tops[i] < down + (max.Y - min.Y) / k; i++)
            {
                var (kind, text, date, author) = _lines[i];
                var y = from.Y + (_tops[i] + (kind == Kind.First ? 19f : Height(kind) * 0.5f)) * k;
                switch (kind)
                {
                    case Kind.Month:
                        MenuParts.Heading(list, 26f, new float2(left, y - 10f * k), k, Accent, text);
                        break;
                    case Kind.Release:
                        var x = left + MenuParts.Heading(list, 28f, new float2(left, y), k, Text, text) + 18f * k;
                        x += MenuParts.Figures(list, 14f, new float2(x, y + 5f * k), k, TextDim, date) + 18f * k;
                        MenuParts.Words(list, 15f, new float2(x, y + 5f * k), k, TextDim, author);
                        break;
                    case Kind.First or Kind.More:
                        if (kind == Kind.First)
                            MenuParts.Words(list, TextHeight, new float2(left, y), k, Accent, "-");
                        MenuParts.Words(list, TextHeight, new float2(left + 21f * k, y), k, Text, text);
                        break;
                }
            }

            MenuParts.Reach(from.Y + (_tops[^1] + 20f) * k);
        }

        MenuParts.End();
    }

    /// Every release's lines, its month's name before the first of each month, its changes wrapped, a gap after it.
    private static (Kind, string, string, string)[] Lay(float k)
    {
        var lines = new List<(Kind, string, string, string)>();
        (int, int)? month = null;
        foreach (var release in Versions.History)
        {
            if (month != (release.Date.Year, release.Date.Month))
            {
                month = (release.Date.Year, release.Date.Month);
                lines.Add((Kind.Month, release.Date.ToString("MMMM yyyy", CultureInfo.InvariantCulture), "", ""));
            }

            lines.Add((Kind.Release, release.Build, release.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), release.Author));
            foreach (var change in release.Changes)
            {
                var kind = Kind.First;
                foreach (var line in MenuParts.Wrapped(change, TextHeight, k, (Across - 21f) * k))
                {
                    lines.Add((kind, line, "", ""));
                    kind = Kind.More;
                }
            }

            lines.Add((Kind.Gap, "", "", ""));
        }

        return [.. lines];
    }
}
