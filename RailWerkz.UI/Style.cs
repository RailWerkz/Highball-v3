using Brutal.ImGuiApi;
using Brutal.Numerics;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace RailWerkz.UI;

/// The look: a near-black palette with one accent colour, the fonts and the interface scale. Everything the
/// toolkit draws reads these, so changing the accent repaints the whole interface on the next frame.
public static class Style
{
    // Neutrals: near-black, the enamel of the plates, hairlines, and three strengths of text.
    public static Rgba Background = Rgba.Hex(0x07090D);
    public static Rgba Surface = Rgba.Hex(0x0C0D0F, 0.97f);
    public static Rgba Raised = Rgba.Hex(0x1A1D22);
    public static Rgba RaisedHover = Rgba.Hex(0x262A31);
    public static Rgba Stroke = new(1f, 1f, 1f, 0.08f);
    public static Rgba StrokeStrong = new(1f, 1f, 1f, 0.16f);
    public static Rgba Text = Rgba.Hex(0xEDF1F7);
    public static Rgba TextDim = Rgba.Hex(0x8C96A8);
    public static Rgba TextFaint = Rgba.Hex(0x566072);

    /// The deck's neutrals, kept to switch back to from the editor's.
    private static readonly (Rgba Background, Rgba Surface, Rgba Raised, Rgba RaisedHover, Rgba Stroke, Rgba StrokeStrong, Rgba Text, Rgba TextDim, Rgba TextFaint) Deck =
        (Background, Surface, Raised, RaisedHover, Stroke, StrokeStrong, Text, TextDim, TextFaint);

    /// The working screens' neutrals (the editor): flat greys, like any editor.
    private static readonly (Rgba Background, Rgba Surface, Rgba Raised, Rgba RaisedHover, Rgba Stroke, Rgba StrokeStrong, Rgba Text, Rgba TextDim, Rgba TextFaint) Work =
        (Rgba.Hex(0x191919), Rgba.Hex(0x333333), Rgba.Hex(0x474747), Rgba.Hex(0x555555), new(1f, 1f, 1f, 0.05f), new(1f, 1f, 1f, 0.10f),
         Rgba.Hex(0xD2D2D2), Rgba.Hex(0x9A9A9A), Rgba.Hex(0x6E6E6E));

    /// The editor's chrome, set apart from its panels: the bars round the edge (menu, status, tools, panel tabs) a step darker,
    /// panels the surface, the gaps between them darkest; fields sunk a step darker than the panel they're on.
    public static readonly Rgba Chrome = Rgba.Hex(0x282828);
    public static readonly Rgba Sunken = Rgba.Hex(0x2B2B2B);
    public static readonly Rgba Field = Rgba.Hex(0x262626), FieldHover = Rgba.Hex(0x2E2E2E);

    /// Whether the working screens' look is on: their greys and a plain sans face, sentence case, no spaced capitals.
    public static bool Editor { get; private set; }

    /// Switches between the deck's look (the splash and menus) and the editor's; called once a frame for the top screen.
    public static void UseEditor(bool on)
    {
        if (on == Editor)
            return;
        Editor = on;
        (Background, Surface, Raised, RaisedHover, Stroke, StrokeStrong, Text, TextDim, TextFaint) = on ? Work : Deck;
        (Regular, Medium, Bold, Heavy) = on ? _editorFonts : _deckFonts;
        if (!Regular.IsNull())
            ImGui.GetIO().FontDefault = Regular;
        ApplyImGui();
    }

    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _deckFonts;
    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _editorFonts;

    // Status colours, named for the signals they borrow from.
    public static readonly Rgba Clear = Rgba.Hex(0x3DDC97);
    public static readonly Rgba Stop = Rgba.Hex(0xFF5A5F);

    /// The accent: buttons, the selection, focus rings.
    public static Rgba Accent = Rgba.Hex(0xFF9F1C);

    public readonly record struct AccentDef(string Name, Rgba Color);

    public static readonly AccentDef[] Accents =
    [
        new("SIGNAL", Rgba.Hex(0xFF9F1C)),
        new("CLEAR", Rgba.Hex(0x3DDC97)),
        new("COBALT", Rgba.Hex(0x4D8DFF)),
        new("CRIMSON", Rgba.Hex(0xFF4F64)),
        new("ORCHID", Rgba.Hex(0xC07BFF)),
        new("BRASS", Rgba.Hex(0xD9B26A)),
    ];

    public static int FindAccent(string name)
    {
        for (var i = 0; i < Accents.Length; i++)
        {
            if (string.Equals(Accents[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return 0;
    }

    public static void SetAccent(string name)
    {
        Accent = Accents[FindAccent(name)].Color;
        ApplyImGui();
    }

    /// ImGui's own widgets in the same palette and proportions as the rest of the interface.
    public static void ApplyImGui()
    {
        var style = ImGui.GetStyle();
        var editor = Editor;
        style.WindowPadding = new float2(12f, 10f);
        style.WindowRounding = 0f;
        style.WindowBorderSize = 1f;
        style.PopupRounding = 4f;
        style.PopupBorderSize = 1f;
        style.FramePadding = editor ? new float2(6f, 3f) : new float2(8f, 5f);
        style.FrameRounding = editor ? 2f : 4f;
        style.ItemSpacing = editor ? new float2(5f, 4f) : new float2(6f, 6f);
        style.FrameBorderSize = editor ? 1f : 0f;
        style.TabRounding = editor ? 2f : 4f;
        style.TabBarBorderSize = 1f;
        style.ItemInnerSpacing = new float2(6f, 4f);
        style.ScrollbarSize = 10f;
        style.ScrollbarRounding = 4f;
        style.GrabMinSize = 10f;
        style.GrabRounding = 3f;
        style.SeparatorTextBorderSize = 1f;
        style.SeparatorTextPadding = new float2(0f, 4f);

        void Set(ImGuiCol slot, Rgba c) => style.Colors[(int)slot] = new float4(c.R, c.G, c.B, c.A);
        var clear = new Rgba(0f, 0f, 0f, 0f);
        Set(ImGuiCol.Text, Text);
        Set(ImGuiCol.TextDisabled, TextDim);
        Set(ImGuiCol.WindowBg, Surface);
        Set(ImGuiCol.ChildBg, clear);
        Set(ImGuiCol.PopupBg, Rgba.Hex(0x121417));
        Set(ImGuiCol.Border, StrokeStrong);
        Set(ImGuiCol.BorderShadow, clear);
        Set(ImGuiCol.FrameBg, Raised);
        Set(ImGuiCol.FrameBgHovered, RaisedHover);
        Set(ImGuiCol.FrameBgActive, RaisedHover);
        Set(ImGuiCol.TitleBg, Surface);
        Set(ImGuiCol.TitleBgActive, Raised);
        Set(ImGuiCol.TitleBgCollapsed, Surface);
        Set(ImGuiCol.MenuBarBg, editor ? Background : Surface);
        Set(ImGuiCol.ScrollbarBg, clear);
        Set(ImGuiCol.ScrollbarGrab, StrokeStrong);
        Set(ImGuiCol.ScrollbarGrabHovered, TextFaint);
        Set(ImGuiCol.ScrollbarGrabActive, TextDim);
        Set(ImGuiCol.CheckMark, Accent);
        Set(ImGuiCol.SliderGrab, Accent);
        Set(ImGuiCol.SliderGrabActive, Accent);
        Set(ImGuiCol.Button, Raised);
        Set(ImGuiCol.ButtonHovered, RaisedHover);
        Set(ImGuiCol.ButtonActive, Accent.WithAlpha(0.55f));
        Set(ImGuiCol.Header, Raised);
        Set(ImGuiCol.HeaderHovered, RaisedHover);
        Set(ImGuiCol.HeaderActive, RaisedHover);
        Set(ImGuiCol.Separator, StrokeStrong);
        Set(ImGuiCol.SeparatorHovered, StrokeStrong);
        Set(ImGuiCol.SeparatorActive, Accent);
        Set(ImGuiCol.ResizeGrip, clear);
        Set(ImGuiCol.ResizeGripHovered, StrokeStrong);
        Set(ImGuiCol.ResizeGripActive, Accent);
        Set(ImGuiCol.PlotLines, Accent);
        Set(ImGuiCol.PlotLinesHovered, Text);
        Set(ImGuiCol.PlotHistogram, Accent);
        Set(ImGuiCol.PlotHistogramHovered, Text);
        Set(ImGuiCol.TableHeaderBg, Raised);
        Set(ImGuiCol.TableBorderStrong, StrokeStrong);
        Set(ImGuiCol.TableBorderLight, Stroke);
        Set(ImGuiCol.TableRowBg, clear);
        Set(ImGuiCol.TableRowBgAlt, Stroke);
        Set(ImGuiCol.TextSelectedBg, Accent.WithAlpha(0.3f));

        if (editor)
        {
            Set(ImGuiCol.MenuBarBg, Chrome);
            Set(ImGuiCol.TitleBg, Chrome);
            Set(ImGuiCol.TitleBgActive, Chrome);
            Set(ImGuiCol.TitleBgCollapsed, Chrome);
            Set(ImGuiCol.ChildBg, Sunken);
            Set(ImGuiCol.Border, Rgba.Hex(0x232323));
            Set(ImGuiCol.Separator, Rgba.Hex(0x232323));
            Set(ImGuiCol.FrameBg, Field);
            Set(ImGuiCol.FrameBgHovered, FieldHover);
            Set(ImGuiCol.FrameBgActive, FieldHover);
            Set(ImGuiCol.PopupBg, Rgba.Hex(0x2B2B2B));
            Set(ImGuiCol.TableHeaderBg, Chrome);
            Set(ImGuiCol.DockingEmptyBg, Background);
            Set(ImGuiCol.Tab, Chrome);
            Set(ImGuiCol.TabHovered, RaisedHover);
            Set(ImGuiCol.TabSelected, Surface);
            Set(ImGuiCol.TabSelectedOverline, Accent);
            Set(ImGuiCol.TabDimmed, Chrome);
            Set(ImGuiCol.TabDimmedSelected, Surface);
            Set(ImGuiCol.Header, Raised);
            Set(ImGuiCol.HeaderHovered, RaisedHover);
            Set(ImGuiCol.HeaderActive, Accent.WithAlpha(0.35f));
        }
    }

    /// Text drawn on the accent: dark on light accents, white on dark ones.
    public static Rgba OnAccent => Accent.R * 0.299f + Accent.G * 0.587f + Accent.B * 0.114f > 0.55f ? Rgba.Hex(0x0B0D12) : Rgba.White;

    // Fonts. Inter (drop Inter-Regular/Medium/SemiBold/Bold.ttf into Content/Fonts) if it's there, otherwise
    // JetBrains Mono, which ships with the game. Mono is always loaded for figures and readouts.
    public static ImFontPtr Regular { get; private set; }
    public static ImFontPtr Medium { get; private set; }
    public static ImFontPtr Bold { get; private set; }
    public static ImFontPtr Heavy { get; private set; }
    public static ImFontPtr Mono { get; private set; }
    public static ImFontPtr MonoBold { get; private set; }

    /// A cab screen's face: Windows' own Arial Bold, as the real ones look; without it, Heavy.
    public static ImFontPtr Screen { get; private set; }

    /// The face of a Windows program's own windows: Segoe UI Bold; without it, MonoBold.
    public static ImFontPtr SystemBold { get; private set; }

    /// The same, not bold: the TMDS window's top.
    public static ImFontPtr SystemPlain { get; private set; }

    /// The stock cab screens' other faces (their layouts name them): Arial, and Segoe UI Semibold; without them, Screen and SystemBold.
    public static ImFontPtr ScreenPlain { get; private set; }
    public static ImFontPtr SystemSemibold { get; private set; }

    /// After the ImGui context exists, before the first frame.
    public static void LoadFonts()
    {
        var io = ImGui.GetIO();

        ImFontPtr Load(string file, ImFontPtr fallback)
        {
            var path = ContentPath.Font(file);
            if (!File.Exists(path))
                return fallback;

            var font = io.Fonts.AddFontFromFileTTF(path, 18f);
            return font.IsNull() ? fallback : font;
        }

        Mono = Load("JetBrainsMono-Regular.ttf", default);
        MonoBold = Load("JetBrainsMono-Bold.ttf", Mono);
        var monoLight = Load("JetBrainsMono-Light.ttf", Mono);
        var monoHeavy = Load("JetBrainsMono-ExtraBold.ttf", MonoBold);

        // Inter comes as a set or not at all; without it the mono family stands in at every weight.
        if (File.Exists(ContentPath.Font("Inter-Regular.ttf")))
        {
            Regular = Load("Inter-Regular.ttf", Mono);
            Medium = Load("Inter-Medium.ttf", Regular);
            Bold = Load("Inter-SemiBold.ttf", Medium);
            Heavy = Load("Inter-Bold.ttf", Bold);
        }
        else
        {
            Regular = monoLight;
            Medium = Mono;
            Bold = MonoBold;
            Heavy = monoHeavy;
        }

        if (Regular.IsNull())
            Log.Warn("No fonts found in Content/Fonts; using ImGui's default");
        else
            io.FontDefault = Regular;
        _deckFonts = (Regular, Medium, Bold, Heavy);
        var arial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arialbd.ttf");
        Screen = File.Exists(arial) && io.Fonts.AddFontFromFileTTF(arial, 18f) is var face && !face.IsNull() ? face : Heavy;
        var segoe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeuib.ttf");
        SystemBold = File.Exists(segoe) && io.Fonts.AddFontFromFileTTF(segoe, 18f) is var bold && !bold.IsNull() ? bold : MonoBold;
        var segoePlain = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        SystemPlain = File.Exists(segoePlain) && io.Fonts.AddFontFromFileTTF(segoePlain, 18f) is var plain && !plain.IsNull() ? plain : SystemBold;
        var arialPlain = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        ScreenPlain = File.Exists(arialPlain) && io.Fonts.AddFontFromFileTTF(arialPlain, 18f) is var ap && !ap.IsNull() ? ap : Screen;
        var segoeSemi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguisb.ttf");
        SystemSemibold = File.Exists(segoeSemi) && io.Fonts.AddFontFromFileTTF(segoeSemi, 18f) is var semi && !semi.IsNull() ? semi : SystemBold;

        // The editor's face: JetBrains Mono, at its regular weight for text (the deck's light is too thin at panel sizes).
        _editorFonts = Mono.IsNull() ? _deckFonts : (Mono, Mono, MonoBold, monoHeavy);
    }

    /// The interface scale: 1 at 1080 lines, so the menus read the same on any screen.
    public static float Scale { get; set; } = 1f;

    public static float S(float v) => v * Scale;

    /// One of a choice's buttons, lit in its colour when it's the one chosen.
    public static bool Segment(string label, bool on, float2 size, Rgba color)
    {
        if (on)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, color.WithAlpha(0.30f).Float4);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, color.WithAlpha(0.38f).Float4);
        }

        var clicked = ImGui.Button(label, size);
        if (on)
            ImGui.PopStyleColor(2);
        return clicked;
    }

    /// The slider being held, and the step its handle was last in.
    private static ImGuiID _sliderHeld;
    private static int _sliderStep;

    /// A slider: its label on the left and its value on the right, then the game's slider (Frame.Slider: a thin line filled up to the
    /// value, a square handle, white while it's hovered or dragged), ticking as it's moved across each of 24 steps. Clicked anywhere on
    /// the track, it jumps there. Dim, and not to be moved, when it's off.
    public static void Slider(string id, string label, ref float value, float min, float max, float width, string format, bool enabled = true,
        Func<float, string>? show = null)
    {
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var shown = show?.Invoke(value) ?? value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        var labelHeight = ImGui.CalcTextSize(label).Y;
        list.AddText(at, enabled ? TextDim : TextFaint, label);
        list.AddText(new float2(at.X + width - ImGui.CalcTextSize(shown).X, at.Y), enabled ? Text : TextFaint, shown);

        var (knob, height) = (S(7f), S(22f));
        var top = at.Y + labelHeight + S(4f);
        ImGui.SetCursorScreenPos(new float2(at.X, top));
        ImGui.BeginDisabled(!enabled);
        ImGui.InvisibleButton(id, new float2(width, height));
        var active = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        ImGui.EndDisabled();
        var (left, right) = (at.X + knob, at.X + width - knob);
        var was = value;
        if (enabled && active)
            value = Math.Clamp(min + (ImGui.GetIO().MousePos.X - left) / (right - left) * (max - min), min, max);

        var middle = top + height * 0.5f;
        var lit = enabled && (active || hovered);
        WidgetSounds.Quiet();
        // (Ticking as the handle crosses a step, from the step it was last in while held: not from the value given back, which whoever
        // owns it may have snapped since, else held still between a snapped value's step and the pointer's it'd tick every frame.)
        if (enabled && active)
        {
            var item = ImGui.GetItemID();
            var step = Step(value, min, max, 24);
            if (_sliderHeld != item)
                (_sliderHeld, _sliderStep) = (item, Step(was, min, max, 24));
            if (step != _sliderStep)
                Sfx.Slider();
            _sliderStep = step;
        }
        else if (_sliderHeld == ImGui.GetItemID())
            _sliderHeld = default;
        Frame.Slider(list, new float2(left, middle), right - left, (value - min) / (max - min), enabled, lit);
    }

    /// A row as tall as a button: a name on the left, dim, and a value on the right (in a colour: Text, or another to draw the eye), each
    /// centred down it, so rows of names and rows of buttons line up across columns side by side.
    public static void LabelRow(string name, string value, float width, Rgba? colour = null)
    {
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        ImGui.Dummy(new float2(width, height));
        var list = ImGui.GetWindowDrawList();
        var y = at.Y + (height - ImGui.GetTextLineHeight()) * 0.5f;
        list.AddText(new float2(at.X, y), TextDim, name);
        list.AddText(new float2(at.X + width - ImGui.CalcTextSize(value).X, y), colour ?? Text, value);
    }

    /// A control set in steps (a throttle's notches): its label on the left and its setting on the right (as shown), then a cell for
    /// each step past nought, those up to the setting lit in its colour; clicked or dragged across, it's set to the cell under the
    /// pointer (left of the first, nought); the mouse wheel over it steps it. Its setting, changed or not.
    public static int Notches(string id, string label, int value, int most, float width, Func<int, string> show, Rgba colour)
    {
        var list = ImGui.GetWindowDrawList();
        LabelRow(label, show(value), width);
        var at = ImGui.GetCursorScreenPos();
        var (height, gap, nought) = (ImGui.GetFrameHeight(), S(3f), S(14f));
        var top = at.Y;
        ImGui.InvisibleButton(id, new float2(width, height));
        var (active, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        WidgetSounds.Quiet();
        var was = value;
        var cell = (width - nought - gap * most) / most;
        if (active)
        {
            var x = ImGui.GetIO().MousePos.X - at.X - nought - gap;
            value = x < 0f ? 0 : Math.Clamp((int)(x / (cell + gap)) + 1, 1, most);
        }
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            value = Math.Clamp(value + Math.Sign(wheel), 0, most);
        if (value != was)
            Sfx.Slider();

        var round = S(3f);
        list.AddRectFilled(new float2(at.X, top), new float2(at.X + nought, top + height), value == 0 ? StrokeStrong : Raised, round);
        for (var k = 1; k <= most; k++)
        {
            var x0 = at.X + nought + gap + (k - 1) * (cell + gap);
            var fill = k <= value ? colour : hovered || active ? RaisedHover : Raised;
            list.AddRectFilled(new float2(x0, top), new float2(x0 + cell, top + height), fill, round);
        }

        return value;
    }

    /// A lever (a brake handle's travel, 0 to 1): its label on the left and its setting on the right (as shown), then a slot cut into
    /// steps by ticks, filled in its colour up to the setting, and a handle across it there (lit in the colour while it's hovered or
    /// dragged). Clicked anywhere along it, it goes there; the mouse wheel over it moves it a step. Its setting, changed or not.
    public static float Lever(string id, string label, float value, float width, Func<float, string> show, Rgba colour)
    {
        const int Steps = 10;
        var list = ImGui.GetWindowDrawList();
        LabelRow(label, show(value), width);
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        var (slot, handle) = (S(8f), new float2(S(10f), height - S(2f)));
        var top = at.Y;
        ImGui.InvisibleButton(id, new float2(width, height));
        var (active, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        WidgetSounds.Quiet();
        var was = value;
        var (left, right) = (at.X + handle.X * 0.5f, at.X + width - handle.X * 0.5f);
        if (active)
            value = Math.Clamp((ImGui.GetIO().MousePos.X - left) / (right - left), 0f, 1f);
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            value = Math.Clamp(MathF.Round(value * Steps + MathF.Sign(wheel)) / Steps, 0f, 1f);
        if (Step(was, 0f, 1f, Steps) != Step(value, 0f, 1f, Steps))
            Sfx.Slider();

        var middle = top + height * 0.5f;
        var x = left + (right - left) * value;
        list.AddRectFilled(new float2(at.X, middle - slot * 0.5f), new float2(at.X + width, middle + slot * 0.5f), Raised, slot * 0.5f);
        if (value > 0f)
            list.AddRectFilled(new float2(at.X, middle - slot * 0.5f), new float2(x, middle + slot * 0.5f), colour.WithAlpha(0.85f), slot * 0.5f);
        for (var k = 1; k < Steps; k++)
        {
            var tick = left + (right - left) * k / Steps;
            list.AddLine(new float2(tick, middle - slot * 0.5f), new float2(tick, middle + slot * 0.5f), Surface.WithAlpha(0.7f), S(1f));
        }

        var lit = active || hovered;
        var (min, max) = (new float2(x - handle.X * 0.5f, middle - handle.Y * 0.5f), new float2(x + handle.X * 0.5f, middle + handle.Y * 0.5f));
        list.AddRectFilled(min - new float2(S(2f), S(2f)), max + new float2(S(2f), S(2f)), lit ? colour.WithAlpha(0.45f) : Surface, S(4f));
        list.AddRectFilled(min, max, Text, S(3f));
        list.AddLine(new float2(x, min.Y + S(5f)), new float2(x, max.Y - S(5f)), Raised, S(1.5f));
        return value;
    }

    /// Which of so many equal steps of a range a value's in (the last step's end counted in it).
    private static int Step(float value, float min, float max, int steps) => Math.Min((int)((value - min) / (max - min) * steps), steps - 1);

    /// A value stepped down or up between two arrows, its words in the middle, as wide as given. -1, 0 or +1 (clicked).
    public static int Stepper(string id, string words, float width)
    {
        var arrow = new float2(ImGui.GetFrameHeight(), 0f);
        var step = ImGui.ArrowButton($"##{id}down", ImGuiDir.Left) ? -1 : 0;
        ImGui.SameLine(0f, 0f);
        var at = ImGui.GetCursorScreenPos();
        var middle = width - arrow.X * 2f;
        ImGui.Dummy(new float2(middle, ImGui.GetFrameHeight()));
        var size = ImGui.CalcTextSize(words);
        ImGui.GetWindowDrawList().AddText(at + new float2((middle - size.X) * 0.5f, (ImGui.GetFrameHeight() - size.Y) * 0.5f), Text, words);
        ImGui.SameLine(0f, 0f);
        if (ImGui.ArrowButton($"##{id}up", ImGuiDir.Right))
            step = 1;
        return step;
    }

    /// A section's heading, as the overlays' cards have them: its name in the accent, a little room over it.
    public static void Section(string name)
    {
        ImGui.Dummy(new float2(0f, S(2f)));
        ImGui.GetWindowDrawList().AddText(ImGui.GetCursorScreenPos(), Accent, name);
        ImGui.Dummy(new float2(0f, ImGui.CalcTextSize(name).Y));
    }

    /// A state shown as a button to change it: its words in their colour on a wash of it ("APPLIED" in red, "RUNNING" in green), as wide
    /// as given. Whether it's clicked.
    public static bool Pill(string id, string words, Rgba colour, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, colour.WithAlpha(0.14f).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, colour.WithAlpha(0.22f).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, colour.WithAlpha(0.30f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Text, colour.Float4);
        var clicked = ImGui.Button($"{words}##{id}", new float2(width, 0f));
        ImGui.PopStyleColor(4);
        return clicked;
    }

    /// A row of a reading: its name on the left, dim, and its value on the right (in a colour: Text, or another to draw the eye).
    public static void Reading(string name, string value, float width, Rgba? colour = null)
    {
        var at = ImGui.GetCursorScreenPos();
        var list = ImGui.GetWindowDrawList();
        list.AddText(at, TextDim, name);
        list.AddText(new float2(at.X + width - ImGui.CalcTextSize(value).X, at.Y), colour ?? Text, value);
        ImGui.Dummy(new float2(width, ImGui.CalcTextSize(name).Y));
    }
}
