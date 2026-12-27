using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V5's frame: a flat working screen, after a mission editor's.
/// - Along the top the menus, the route and the search; under them every tool at once, small pictures in their groups, named under the
///   pointer; then one row with the name of the tool that's on and what the view shows, always in the same place. A tool's own settings
///   lie in a strip over the view's top, there only while it has any.
/// - Down the left the Hierarchy, down the right the Properties, in pages; along the bottom the problems, the console, the grade profile
///   and the route's tables (EditorScreen.V5Panels).
/// The tools, their settings and the search are EDITOR_V4's; the look is the theme's (its own: Slate, unless another's picked), drawn flat (Style.Flat).
public sealed partial class EditorScreen
{
    /// How wide the Hierarchy and the Properties are and how tall the bottom is, to begin with.
    private static readonly (float Left, float Right, float Bottom) SizesV5 = (236f, 313f, 225f);

    private static readonly string[] StripNames = ["TRACK", "SIGNAL", "ROAD", "SCENERY", "TERRAIN", "ROUTE"];

    /// The tools no one subject has to itself, by name: a group of their own at the end, in this order.
    private static readonly string[] CommonTools = ["Measure", "Download map", "Route map", "Grade profile", "Statistics"];

    private static float RowHeight => S(28f);
    private static float HeadHeight => S(26f);
    private static float FootHeight => S(22f);

    /// The tools' buttons, the room at each end of a group, and how tall a row of groups is, its names under it.
    private static float2 StripButton => new(MathF.Round(S(25f)), MathF.Round(S(27f)));
    private static float StripPad => MathF.Round(S(8f));
    private static float StripRow => MathF.Round(S(46f));

    /// How many rows the groups take (one, but in a window too narrow for them all side by side).
    private int _stripRows = 1;

    /// Where the tools end, and the row under them starts.
    private float StripFoot => MathF.Round(MenuHeight) + StripRow * _stripRows;

    private (string Name, (WorkTool Tool, Workspace? Subject)[] Tools)[]? _stripGroups;

    /// Every tool in its group: Select and Move, each subject's own, then those they share.
    private (string Name, (WorkTool Tool, Workspace? Subject)[] Tools)[] StripGroups => _stripGroups ??= MakeStripGroups();

    private (string Name, (WorkTool Tool, Workspace? Subject)[] Tools)[] MakeStripGroups()
    {
        var every = Tools.SelectMany((groups, w) => groups.SelectMany(g => g).Select(tool => (Tool: tool, Subject: (Workspace?)w))).ToList();
        return
        [
            ("SELECT", [.. SelectTools.Select(tool => (tool, (Workspace?)null))]),
            .. StripNames.Select((name, w) => (name, every.Where(t => t.Subject == (Workspace)w && !CommonTools.Contains(t.Tool.Name)).ToArray())),
            ("TOOLS", [.. CommonTools.Select(name => every.First(t => t.Tool.Name == name))]),
        ];
    }

    /// Where each group starts in a window so wide, one after another, on to another row where the next doesn't fit; and how many rows.
    private (float2[] At, int Rows) StripPlaces(float width)
    {
        var at = new float2[StripGroups.Length];
        var (x, row) = (0f, 0);
        for (var k = 0; k < at.Length; k++)
        {
            var wide = StripWide(k);
            if (x > 0f && x + wide > width)
                (x, row) = (0f, row + 1);
            at[k] = new float2(x, MathF.Round(MenuHeight) + StripRow * row);
            x += wide;
        }

        return (at, row + 1);
    }

    private float StripWide(int group) => StripButton.X * StripGroups[group].Tools.Length + StripPad * 2f;

    /// Whether the tool that's on had any settings, last frame.
    private bool _settingsUp;

    private void LayOutV5(float2 size)
    {
        _stripRows = StripPlaces(size.X).Rows;
        var top = MathF.Round(StripFoot + RowHeight);
        var foot = MathF.Round(size.Y - FootHeight);
        var line = PanelGap;
        var most = MathF.Max(size.X - S(320f), 0f) * 0.5f;
        var left = _showOutliner ? MathF.Round(MathF.Min(S(_leftWidth), most)) : 0f;
        var right = _showInspector ? MathF.Round(MathF.Min(S(_rightWidth), most)) : 0f;
        var bottom = _bottomShown ? MathF.Round(Math.Clamp(S(_bottomHeight), S(80f), MathF.Max(foot - top - S(140f), S(80f)))) : 0f;
        _leftBox = (new float2(0f, top), new float2(left, foot));
        _rightBox = (new float2(size.X - right, top), new float2(size.X, foot));
        _bottomBox = (new float2(left + (left > 0f ? line : 0f), foot - bottom), new float2(size.X - right - (right > 0f ? line : 0f), foot));
        // (A dark gap between the view and each panel, and between the panels.)
        _viewport = (new float2(left + (left > 0f ? line : 0f), top), new float2(size.X - right - (right > 0f ? line : 0f), foot - bottom - (bottom > 0f ? line : 0f)));
        _benchFoot = top + (_settingsUp ? SettingsTall : 0f);
    }

    private static float PanelGap => MathF.Round(S(3f));

    /// A panel's edge, a line all round it: over what's in it.
    private static void PanelEdge(float2 min, float2 max) =>
        ImGui.GetWindowDrawList().AddRect(min, max, Rgba.Lerp(StrokeStrong, TextFaint, 0.35f), 0f, ImDrawFlags.None, MathF.Max(1f, MathF.Floor(Scale)));

    private float SettingsTall => MathF.Round(RowHeight + (_lineRows - 1) * LineStep);

    private void DrawFrameV5(ImDrawListPtr deck, float2 size)
    {
        FollowTool();
        // (The gaps between the view and the panels.)
        var (min, max) = _viewport;
        deck.AddRectFilled(new float2(_leftBox.Max.X, min.Y), new float2(min.X, _leftBox.Max.Y), BevelDark);
        deck.AddRectFilled(new float2(max.X, min.Y), new float2(_rightBox.Min.X, _rightBox.Max.Y), BevelDark);
        deck.AddRectFilled(new float2(min.X, max.Y), new float2(max.X, _bottomBox.Min.Y), BevelDark);

        DrawMenusV4();
        DrawTop(size);
        DrawStrip(size);
        DrawViewRow(size);
        DrawToolSettings();
        DrawHierarchyV5();
        DrawPropertiesV5();
        DrawBottomV5();
        DrawFoot(size);
        DrawToast(deck);
    }

    /// The editor's name, before its menus.
    private static void EditorNameV5()
    {
        ImGui.SetCursorPosX(S(12f));
        ImGui.PushFont(Bold, S(16f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Text.Float4, "ROUTE EDITOR");
        ImGui.PopFont();
    }

    // --- The row under the tools: the tool that's on, and the view. ---

    /// The mode that's on, whichever group it's in.
    private WorkTool? ModeNow()
    {
        if (_selectMode)
            return null;
        for (var w = 0; w < Tools.Length; w++)
            if (ModeOn((Workspace)w) is { } mode)
                return mode;
        return null;
    }

    private void DrawViewRow(float2 size)
    {
        var (top, foot) = (StripFoot, MathF.Round(StripFoot + RowHeight));
        BeginDock("##v5view", new float2(0f, top), new float2(size.X, foot), Surface, default, band: true);
        var name = ModeNow()?.Name ?? (_tool == Tool.Board && !_selectMode ? "Dispatcher board" : _selectMode && !VerbOn(Verb.Select) ? "Move" : "Select");
        var font = S(16f);
        var words = Canvas.TextSize(Bold, font, name.ToUpperInvariant());
        Canvas.Text(ImGui.GetWindowDrawList(), Bold, font, new float2(S(12f), MathF.Round(top + (foot - top - words.Y) * 0.5f)), Text, name.ToUpperInvariant());

        var middle = (top + foot) * 0.5f;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(14f), 0f));
        ImGui.SetCursorScreenPos(new float2(MathF.Round(S(180f)), MathF.Round(middle - ImGui.GetFrameHeight() * 0.5f)));
        if (_world3D)
        {
            StripLabel("Colour by", middle);
            ColourByCombo();
            ImGui.SameLine();
            StripLabel("Fly speed", middle);
            ImGui.SetNextItemWidth(S(90f));
            var speed = _fly.Speed;
            if (ImGui.SliderFloat("##v5flyspeed", ref speed, FlyCamera.MinSpeed, FlyCamera.MaxSpeed, Units.Speed(speed).Replace("%", "%%"), ImGuiSliderFlags.Logarithmic))
                _fly.SetSpeed(speed);
            Check("Track guides", ref _trackGuides);
            Check("Road guides", ref _roadGuides);
            Check("Satellite", ref _satellite);
            Check("Track circuits", ref _showCircuits);
            Check("Legend", ref _showLegend);
            Check("Compass", ref _showCompass);
            Check("Problem markers", ref _problemMarkers);
        }
        else
        {
            ImGui.Dummy(default);
            Check("OpenStreetMap", ref _osmLayer);
            Check("OpenRailwayMap", ref _railwayLayer);
            Check("Regions", ref _regionsLayer);
            Check("Layers", ref _showLayers);
        }

        ImGui.PopStyleVar();
        ImGui.End();

        void Check(string label, ref bool on)
        {
            ImGui.SameLine();
            Tick(label, $"##v5view{label}", ref on, middle);
        }
    }

    /// A small box ticked while it's on, and its name: either clicked turns it.
    private static void Tick(string label, string id, ref bool on, float middle)
    {
        var (box, at) = (MathF.Round(S(13f)), ImGui.GetCursorScreenPos());
        var words = ImGui.CalcTextSize(label);
        if (ImGui.InvisibleButton(id, new float2(box + S(6f) + words.X, ImGui.GetFrameHeight())))
            on = !on;
        var lit = ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        var min = new float2(at.X, MathF.Round(middle - box * 0.5f));
        list.AddRectFilled(min, min + new float2(box, box), Style.Field);
        list.AddRect(min, min + new float2(box, box), lit ? TextDim : TextFaint, 0f, ImDrawFlags.None, MathF.Max(1f, MathF.Floor(Scale)));
        if (on)
        {
            list.AddLine(min + new float2(box * 0.22f, box * 0.52f), min + new float2(box * 0.42f, box * 0.72f), Text, S(1.6f));
            list.AddLine(min + new float2(box * 0.42f, box * 0.72f), min + new float2(box * 0.79f, box * 0.27f), Text, S(1.6f));
        }

        list.AddText(new float2(at.X + box + S(6f), MathF.Round(middle - words.Y * 0.5f)), lit || on ? Text : TextDim, label);
    }

    /// The settings of the tool that's on, over the view's top; as many rows as they need.
    private void DrawToolSettings()
    {
        var (min, max) = _viewport;
        var tall = _settingsUp ? SettingsTall : 1f;
        BeginDock("##v5settings", min, new float2(max.X, min.Y + tall), _settingsUp ? Surface : Rgba.Clear.WithAlpha(0f), default, band: _settingsUp);
        (_lineRow, _lineStart, _lineEnd) = (0, min.X + S(12f), max.X - S(12f));
        _lineAt = new float2(_lineStart, min.Y + (RowHeight - ControlHeight) * 0.5f);
        var from = _lineAt;
        if (ModeNow() is { } mode)
            ToolSettings(false, mode);
        if (_previewing)
            ClearTestKey();
        _lineRows = _lineRow + 1;
        _settingsUp = _lineRow > 0 || _lineAt.X > from.X;
        ImGui.End();
    }

    // --- The tools. ---

    /// Every tool, small, in its group, the group's name under it.
    private void DrawStrip(float2 size)
    {
        BeginDock("##v5strip", new float2(0f, MathF.Round(MenuHeight)), new float2(size.X, StripFoot), Surface, default, band: true);
        var list = ImGui.GetWindowDrawList();
        var line = MathF.Max(1f, MathF.Floor(Scale));
        var button = StripButton;
        var (places, _) = StripPlaces(size.X);
        for (var g = 0; g < places.Length; g++)
        {
            var (at, wide) = (places[g], StripWide(g));
            var (name, tools) = StripGroups[g];
            for (var k = 0; k < tools.Length; k++)
            {
                var (tool, subject) = tools[k];
                if (!StripKey(tool, at + new float2(StripPad + k * button.X, MathF.Round(S(2f))), button))
                    continue;
                if (tool.Mode && subject is { } to)
                    _workspace = to;
                tool.Pick();
            }

            Centred(list, Regular, S(12.5f), at + new float2(0f, S(29f)), new float2(wide, S(15f)), TextDim, name);
            // (A line between it and the next.)
            list.AddRectFilled(at + new float2(wide - line, S(4f)), at + new float2(wide, StripRow - S(5f)), Stroke);
        }

        ImGui.End();
    }

    private bool StripKey(WorkTool tool, float2 at, float2 size)
    {
        var (on, enabled) = (tool.On(), tool.Enabled?.Invoke() ?? true);
        ImGui.SetCursorScreenPos(at);
        ImGui.BeginDisabled(!enabled);
        var clicked = ImGui.InvisibleButton($"##v5tool{tool.Name}{at.X}", size);
        ImGui.EndDisabled();
        var hovered = enabled && ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        if (on || hovered)
            list.AddRectFilled(at, at + size, on ? Style.Selection : Style.Selection.Fade(0.55f));
        var side = MathF.Round(S(17f));
        var colour = !enabled ? TextFaint : on ? Accent : hovered ? Text : Rgba.Lerp(TextDim, Text, 0.35f);
        DrawGlyph(list, tool.Picture, new float2(MathF.Round(at.X + (size.X - side) * 0.5f), MathF.Round(at.Y + (size.Y - side) * 0.5f)), side, colour, colour, 1f, plain: true);
        // (Its name at once, there being none on it; what it does after a moment.)
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var shortcut = Keyed(tool.Name, tool.Bind);
            ImGui.SetTooltip(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayNormal) ? $"{shortcut}\n{tool.Tip}" : shortcut);
        }

        return clicked && enabled;
    }

    // --- The status bar. ---

    private void DrawFoot(float2 size)
    {
        var top = MathF.Round(size.Y - FootHeight);
        BeginDock("##v5foot", new float2(0f, top), size, Chrome, default);
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(new float2(0f, top), new float2(size.X, top + MathF.Max(1f, MathF.Floor(Scale))), BevelDark);
        var font = S(15.5f);
        var y = MathF.Round(top + (FootHeight - Canvas.TextSize(Regular, font, "0").Y) * 0.5f);
        var frames = string.Create(CultureInfo.InvariantCulture, $"{ImGui.GetIO().Framerate:0} fps");
        var right = size.X - S(12f) - Canvas.TextSize(Regular, font, frames).X;
        Canvas.Text(list, Regular, font, new float2(right, y), TextDim, frames);
        ImGui.SetCursorScreenPos(new float2(right - S(6f), top));
        ImGui.InvisibleButton("##v5frames", new float2(size.X - right + S(6f), FootHeight));
        Tip(string.Create(CultureInfo.InvariantCulture, $"CPU {Game.Instance.CpuMs:0.0} ms, GPU {Game.Instance.GpuMs:0.0} ms"));
        list.PushClipRect(new float2(0f, top), new float2(right - S(14f), size.Y), true);
        var (place, rest) = StatusLeft();
        var x = S(12f);
        foreach (var part in place.Concat(rest))
        {
            var cut = part.IndexOf(' ');
            var (name, value) = (part[..cut].TrimEnd(':').ToUpperInvariant(), part[(cut + 1)..]);
            // (How fast it flies is set, and shown, over the view.)
            if (name == "SPEED")
                continue;
            Canvas.Text(list, Regular, font, new float2(x, y), TextDim, name);
            x += Canvas.TextSize(Regular, font, name).X + S(6f);
            Canvas.Text(list, Regular, font, new float2(x, y), Text, value);
            x += Canvas.TextSize(Regular, font, value).X + S(22f);
        }

        list.PopClipRect();
        ImGui.End();
    }

    // --- Its buttons. ---

    private static float ActionFont => S(14.5f);

    /// A button's words: capitals, but for what's in brackets (a name, a count).
    private static string ActionWords(string name) => name.IndexOf('(') is >= 0 and var cut ? name[..cut].ToUpperInvariant() + name[cut..] : name.ToUpperInvariant();

    private static float ActionWidth(string name) => Canvas.TextSize(Regular, ActionFont, ActionWords(name)).X;

    /// Something done at once: a flat key, its name in small capitals.
    private static bool ActionButton(string label, float2 size)
    {
        var cut = label.IndexOf("##", StringComparison.Ordinal);
        var name = cut < 0 ? label : label[..cut];
        if (size.Y == 0f)
            size.Y = ImGui.GetFrameHeight();
        if (size.X == 0f)
            size.X = ActionWidth(name) + S(22f);
        var at = ImGui.GetCursorScreenPos();
        var pressed = ImGui.InvisibleButton(label, size);
        var (lit, held, alpha) = (ImGui.IsItemHovered(), ImGui.IsItemActive(), ImGui.GetStyle().Alpha);
        var list = ImGui.GetWindowDrawList();
        Bevel(list, at, at + size, held ? Style.Selection : lit ? RaisedHover : Raised, false, alpha);
        list.PushClipRect(at, at + size, true);
        // (Small letters where capitals don't fit; from its start, and its whole name under the pointer, where they don't either.)
        var words = ActionWidth(name) <= size.X - S(8f) ? ActionWords(name) : name;
        var over = Canvas.TextSize(Regular, ActionFont, words).X > size.X - S(8f);
        if (over)
            Canvas.Text(list, Regular, ActionFont, new float2(at.X + S(6f), MathF.Round(at.Y + (size.Y - Canvas.TextSize(Regular, ActionFont, words).Y) * 0.5f)), Text.Fade(alpha), words);
        else
            Centred(list, Regular, ActionFont, at, size, Text.Fade(alpha), words);
        list.PopClipRect();
        if (over)
            Tip(name);
        return pressed;
    }
}
