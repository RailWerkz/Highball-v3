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

    /// The theme's neutrals (Theme.Current), kept to switch back to from the old editor's greys.
    private static (Rgba Background, Rgba Surface, Rgba Raised, Rgba RaisedHover, Rgba Stroke, Rgba StrokeStrong, Rgba Text, Rgba TextDim, Rgba TextFaint) Deck =
        (Background, Surface, Raised, RaisedHover, Stroke, StrokeStrong, Text, TextDim, TextFaint);

    /// The old editor's neutrals: flat greys, like any editor. (EDITOR keeps these; EDITOR_V4 is drawn in the theme.)
    private static readonly (Rgba Background, Rgba Surface, Rgba Raised, Rgba RaisedHover, Rgba Stroke, Rgba StrokeStrong, Rgba Text, Rgba TextDim, Rgba TextFaint) Work =
        (Rgba.Hex(0x191919), Rgba.Hex(0x333333), Rgba.Hex(0x474747), Rgba.Hex(0x555555), new(1f, 1f, 1f, 0.05f), new(1f, 1f, 1f, 0.10f),
         Rgba.Hex(0xD2D2D2), Rgba.Hex(0x9A9A9A), Rgba.Hex(0x6E6E6E));

    /// The editor's chrome, set apart from its panels: the bars round the edge (menu, status, tools, panel tabs) a step darker,
    /// panels the surface, the gaps between them darkest; fields sunk a step darker than the panel they're on.
    public static Rgba Chrome = Rgba.Hex(0x282828);
    public static Rgba Sunken = Rgba.Hex(0x2B2B2B);
    public static Rgba Field = Rgba.Hex(0x262626), FieldHover = Rgba.Hex(0x2E2E2E);
    private static readonly (Rgba Chrome, Rgba Sunken, Rgba Field, Rgba FieldHover) WorkChrome = (Chrome, Sunken, Field, FieldHover);
    private static (Rgba Chrome, Rgba Sunken, Rgba Field, Rgba FieldHover) _themeChrome = WorkChrome;

    /// A window's title bar and a selected row or tab, from the theme.
    public static Rgba Title = Rgba.Hex(0x1A1D22);
    public static Rgba Selection = Rgba.Hex(0x262A31);

    /// A key's lit and shaded edges, and what's let in deepest, from the theme (Theme.BevelLight).
    public static Rgba BevelLight = Rgba.Hex(0x5A5146), BevelDark = Rgba.Hex(0x090807), Well = Rgba.Hex(0x0D0B0A);

    /// Whether the working screens' look is on: their density and the mono face, sentence case, no spaced capitals.
    public static bool Editor { get; private set; }

    /// Whether the working screen is the old editor, in its own greys rather than the theme's.
    public static bool LegacyEditor { get; private set; }

    /// Whether the working screen is EDITOR_V5: flat, a hairline round what's pressed or typed in instead of lit and shaded edges, what's
    /// on in the selection's fill, and every word in Windows' own face.
    public static bool Flat { get; private set; }

    /// Switches between the deck's look (the splash and menus) and a working screen's; legacy, the old editor's greys rather than the
    /// theme's. Called as a screen's entered and left.
    public static void UseEditor(bool on, bool legacy = true, bool flat = false)
    {
        legacy &= on;
        flat &= on && !legacy;
        if (on == Editor && legacy == LegacyEditor && flat == Flat)
            return;
        (Editor, LegacyEditor, Flat) = (on, legacy, flat);
        (Background, Surface, Raised, RaisedHover, Stroke, StrokeStrong, Text, TextDim, TextFaint) = legacy ? Work : Deck;
        (Chrome, Sunken, Field, FieldHover) = legacy ? WorkChrome : _themeChrome;
        (Regular, Medium, Bold, Heavy) = !on ? _deckFonts : legacy ? _editorFonts : flat ? _flatFonts : _softFonts;
        if (!Regular.IsNull())
            ImGui.GetIO().FontDefault = Regular;
        ApplyImGui();
    }

    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _deckFonts;
    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _editorFonts;
    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _softFonts;
    private static (ImFontPtr, ImFontPtr, ImFontPtr, ImFontPtr) _flatFonts;

    // Status colours, named for the aspects they borrow from: clear, approach, stop; and plain information.
    public static Rgba Clear = Rgba.Hex(0x3DDC97);
    public static Rgba Approach = Rgba.Hex(0xFFC14D);
    public static Rgba Stop = Rgba.Hex(0xFF5A5F);
    public static Rgba Info = Rgba.Hex(0x6CB8FF);

    /// The accent: buttons, the selection, focus rings.
    public static Rgba Accent = Rgba.Hex(0xFF9F1C);

    /// Text drawn on the accent.
    public static Rgba OnAccent { get; private set; } = Rgba.Hex(0x0B0D12);

    /// The theme's room and corners (Theme): in a window, in a button or field, between items; the corner radius and hairline width.
    public static float ThemePad = 8f, ThemeFramePad = 4f, ThemeGap = 4f, ThemeRounding, ThemeBorder = 1f;

    /// The interface repainted in a theme (Theme.Use): every colour above but the old editor's greys, then ImGui's own.
    public static void ApplyTheme(Theme t)
    {
        Deck = (t.Background, t.Panel, t.Raised, t.RaisedHover, t.Border.Fade(0.5f), t.Border, t.Text, t.TextDim, t.TextFaint);
        _themeChrome = (t.Bar, Rgba.Mix(t.Panel, t.Background, 0.5f), t.Field, Rgba.Mix(t.Field, t.RaisedHover, 0.5f));
        (Title, Selection, Accent, OnAccent) = (t.Title, t.Selection, t.Accent, t.OnAccent);
        (BevelLight, BevelDark, Well) = (t.BevelLight, t.BevelDark, t.Well);
        (Clear, Approach, Stop, Info) = (t.Clear, t.Approach, t.Stop, t.Info);
        (ThemePad, ThemeFramePad, ThemeGap, ThemeRounding, ThemeBorder) = (t.Pad, t.FramePad, t.Gap, t.Rounding, t.BorderSize);
        if (!LegacyEditor)
        {
            (Background, Surface, Raised, RaisedHover, Stroke, StrokeStrong, Text, TextDim, TextFaint) = Deck;
            (Chrome, Sunken, Field, FieldHover) = _themeChrome;
        }

        ApplyImGui();
    }

    /// ImGui's own widgets in the same palette and proportions as the rest of the interface.
    public static void ApplyImGui()
    {
        if (LegacyEditor)
            ApplyLegacyEditor();
        else
            ApplyThemed();
    }

    private static void SetColour(ImGuiStylePtr style, ImGuiCol slot, Rgba c) => style.Colors[(int)slot] = new float4(c.R, c.G, c.B, c.A);

    /// The theme's look for ImGui: every state worked out from the theme's colours, the accent kept for what's on, picked or held.
    private static void ApplyThemed()
    {
        var style = ImGui.GetStyle();
        var editor = Editor;
        var round = ThemeRounding;
        style.WindowPadding = editor ? new float2(ThemePad, ThemePad) : new float2(ThemePad + 4f, ThemePad + 2f);
        style.WindowRounding = 0f;
        style.WindowBorderSize = ThemeBorder;
        style.ChildRounding = round;
        style.ChildBorderSize = ThemeBorder;
        style.PopupRounding = round;
        style.PopupBorderSize = ThemeBorder;
        style.FramePadding = editor ? new float2(ThemePad, ThemeFramePad) : new float2(ThemePad, ThemeFramePad + 1f);
        style.FrameRounding = round;
        style.FrameBorderSize = ThemeBorder;
        style.ItemSpacing = editor ? new float2(ThemePad, ThemeGap) : new float2(ThemePad, ThemeGap + 2f);
        style.ItemInnerSpacing = new float2(6f, 4f);
        style.CellPadding = new float2(6f, 3f);
        style.TabRounding = round;
        style.TabBorderSize = 0f;
        style.TabBarBorderSize = ThemeBorder;
        style.TabBarOverlineSize = 2f;
        style.ScrollbarSize = 10f;
        style.ScrollbarRounding = round;
        style.GrabMinSize = 10f;
        style.GrabRounding = round;
        style.SeparatorTextBorderSize = ThemeBorder;
        style.SeparatorTextPadding = new float2(0f, 4f);
        style.WindowMenuButtonPosition = ImGuiDir.None;

        void Set(ImGuiCol slot, Rgba c) => SetColour(style, slot, c);
        var clear = new Rgba(0f, 0f, 0f, 0f);
        Set(ImGuiCol.Text, Text);
        Set(ImGuiCol.TextDisabled, TextDim);
        Set(ImGuiCol.WindowBg, Surface);
        Set(ImGuiCol.ChildBg, editor ? Sunken : clear);
        Set(ImGuiCol.PopupBg, Chrome);
        Set(ImGuiCol.Border, StrokeStrong);
        Set(ImGuiCol.BorderShadow, clear);
        Set(ImGuiCol.FrameBg, Field);
        Set(ImGuiCol.FrameBgHovered, FieldHover);
        Set(ImGuiCol.FrameBgActive, Raised);
        Set(ImGuiCol.TitleBg, Rgba.Mix(Title, Background, 0.35f));
        Set(ImGuiCol.TitleBgActive, Title);
        Set(ImGuiCol.TitleBgCollapsed, Rgba.Mix(Title, Background, 0.55f));
        Set(ImGuiCol.MenuBarBg, Chrome);
        Set(ImGuiCol.ScrollbarBg, clear);
        Set(ImGuiCol.ScrollbarGrab, StrokeStrong);
        Set(ImGuiCol.ScrollbarGrabHovered, TextFaint);
        Set(ImGuiCol.ScrollbarGrabActive, Accent);
        Set(ImGuiCol.CheckMark, Flat ? Text : Accent);
        Set(ImGuiCol.SliderGrab, TextDim);
        Set(ImGuiCol.SliderGrabActive, Accent);
        Set(ImGuiCol.Button, Raised);
        Set(ImGuiCol.ButtonHovered, RaisedHover);
        Set(ImGuiCol.ButtonActive, Accent.WithAlpha(0.55f));
        Set(ImGuiCol.Header, Selection);
        Set(ImGuiCol.HeaderHovered, Rgba.Mix(Selection, Text, 0.12f));
        Set(ImGuiCol.HeaderActive, Rgba.Mix(Selection, Text, 0.22f));
        Set(ImGuiCol.Separator, StrokeStrong);
        Set(ImGuiCol.SeparatorHovered, StrokeStrong);
        Set(ImGuiCol.SeparatorActive, Accent);
        Set(ImGuiCol.ResizeGrip, clear);
        Set(ImGuiCol.ResizeGripHovered, StrokeStrong);
        Set(ImGuiCol.ResizeGripActive, Accent);
        Set(ImGuiCol.Tab, Chrome);
        Set(ImGuiCol.TabHovered, Rgba.Mix(Chrome, Selection, 0.6f));
        Set(ImGuiCol.TabSelected, Surface);
        Set(ImGuiCol.TabSelectedOverline, Accent);
        Set(ImGuiCol.TabDimmed, Chrome);
        Set(ImGuiCol.TabDimmedSelected, Surface);
        Set(ImGuiCol.TabDimmedSelectedOverline, Accent.WithAlpha(0.5f));
        Set(ImGuiCol.DockingPreview, Accent.WithAlpha(0.4f));
        Set(ImGuiCol.DockingEmptyBg, Background);
        Set(ImGuiCol.PlotLines, Accent);
        Set(ImGuiCol.PlotLinesHovered, Text);
        Set(ImGuiCol.PlotHistogram, Accent);
        Set(ImGuiCol.PlotHistogramHovered, Text);
        Set(ImGuiCol.TableHeaderBg, Chrome);
        Set(ImGuiCol.TableBorderStrong, StrokeStrong);
        Set(ImGuiCol.TableBorderLight, Stroke);
        Set(ImGuiCol.TableRowBg, clear);
        Set(ImGuiCol.TableRowBgAlt, Text.WithAlpha(0.025f));
        Set(ImGuiCol.TextSelectedBg, Selection.WithAlpha(0.8f));
        Set(ImGuiCol.NavCursor, Accent);
        Set(ImGuiCol.DragDropTarget, Accent);
        Set(ImGuiCol.ModalWindowDimBg, Background.WithAlpha(0.5f));
    }

    /// The old editor's look, as it was before themes.
    private static void ApplyLegacyEditor()
    {
        var style = ImGui.GetStyle();
        style.WindowPadding = new float2(12f, 10f);
        style.WindowRounding = 0f;
        style.WindowBorderSize = 1f;
        style.ChildRounding = 0f;
        style.ChildBorderSize = 1f;
        style.PopupRounding = 4f;
        style.PopupBorderSize = 1f;
        style.FramePadding = new float2(6f, 3f);
        style.FrameRounding = 2f;
        style.ItemSpacing = new float2(5f, 4f);
        style.FrameBorderSize = 1f;
        style.TabRounding = 2f;
        style.TabBarBorderSize = 1f;
        style.ItemInnerSpacing = new float2(6f, 4f);
        style.ScrollbarSize = 10f;
        style.ScrollbarRounding = 4f;
        style.GrabMinSize = 10f;
        style.GrabRounding = 3f;
        style.SeparatorTextBorderSize = 1f;
        style.SeparatorTextPadding = new float2(0f, 4f);
        style.WindowMenuButtonPosition = ImGuiDir.Left;

        void Set(ImGuiCol slot, Rgba c) => SetColour(style, slot, c);
        var clear = new Rgba(0f, 0f, 0f, 0f);
        Set(ImGuiCol.Text, Text);
        Set(ImGuiCol.TextDisabled, TextDim);
        Set(ImGuiCol.WindowBg, Surface);
        Set(ImGuiCol.BorderShadow, clear);
        Set(ImGuiCol.FrameBgActive, FieldHover);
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
        Set(ImGuiCol.SeparatorHovered, StrokeStrong);
        Set(ImGuiCol.SeparatorActive, Accent);
        Set(ImGuiCol.ResizeGrip, clear);
        Set(ImGuiCol.ResizeGripHovered, StrokeStrong);
        Set(ImGuiCol.ResizeGripActive, Accent);
        Set(ImGuiCol.PlotLines, Accent);
        Set(ImGuiCol.PlotLinesHovered, Text);
        Set(ImGuiCol.PlotHistogram, Accent);
        Set(ImGuiCol.PlotHistogramHovered, Text);
        Set(ImGuiCol.TableBorderStrong, StrokeStrong);
        Set(ImGuiCol.TableBorderLight, Stroke);
        Set(ImGuiCol.TableRowBg, clear);
        Set(ImGuiCol.TableRowBgAlt, Stroke);
        Set(ImGuiCol.TextSelectedBg, Accent.WithAlpha(0.3f));
        Set(ImGuiCol.MenuBarBg, Chrome);
        Set(ImGuiCol.TitleBg, Chrome);
        Set(ImGuiCol.TitleBgActive, Chrome);
        Set(ImGuiCol.TitleBgCollapsed, Chrome);
        Set(ImGuiCol.ChildBg, Sunken);
        Set(ImGuiCol.Border, Rgba.Hex(0x232323));
        Set(ImGuiCol.Separator, Rgba.Hex(0x232323));
        Set(ImGuiCol.FrameBg, Field);
        Set(ImGuiCol.FrameBgHovered, FieldHover);
        Set(ImGuiCol.PopupBg, Rgba.Hex(0x2B2B2B));
        Set(ImGuiCol.TableHeaderBg, Chrome);
        Set(ImGuiCol.DockingEmptyBg, Background);
        Set(ImGuiCol.Tab, Chrome);
        Set(ImGuiCol.TabHovered, RaisedHover);
        Set(ImGuiCol.TabSelected, Surface);
        Set(ImGuiCol.TabSelectedOverline, Accent);
        Set(ImGuiCol.TabDimmed, Chrome);
        Set(ImGuiCol.TabDimmedSelected, Surface);
        Set(ImGuiCol.TabDimmedSelectedOverline, Accent.WithAlpha(0.5f));
        Set(ImGuiCol.DockingPreview, Accent.WithAlpha(0.4f));
        Set(ImGuiCol.Header, Raised);
        Set(ImGuiCol.HeaderHovered, RaisedHover);
        Set(ImGuiCol.HeaderActive, Accent.WithAlpha(0.35f));
    }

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
        // EDITOR_V4's: the road signs' face for words, a condensed one for headings and plates (Windows' own Bahnschrift, made narrower as
        // it's drawn, without it), mono kept for figures.
        var words = Load("Overpass.ttf", SystemPlain);
        var condensed = Load("BarlowCondensed-SemiBold.ttf", default);
        var bahnschrift = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "bahnschrift.ttf");
        _headingScale = condensed.IsNull() ? 0.82f : 1f;
        _plateFont = !condensed.IsNull() ? condensed
            : File.Exists(bahnschrift) && io.Fonts.AddFontFromFileTTF(bahnschrift, 18f) is var plate && !plate.IsNull() ? plate : SystemSemibold;
        WordFont = words;
        _softFonts = (words, words, _plateFont, _plateFont);
        _flatFonts = (SystemPlain, SystemPlain, SystemSemibold, SystemSemibold);
    }

    /// The face words are set in on EDITOR_V4's panels and a dash (Instruments), whichever screen it's on.
    public static ImFontPtr WordFont { get; private set; }

    /// EDITOR_V4's headings and plates, and how much smaller its face is drawn than its size says (a wider one than the condensed one).
    public static ImFontPtr PlateFont => Flat ? SystemSemibold : _plateFont;
    public static float HeadingScale => Flat ? 0.94f : _headingScale;
    private static ImFontPtr _plateFont;
    private static float _headingScale = 1f;

    /// A size for words, given as EDITOR_V4's face has it: Windows' own is smaller in its box, so set larger.
    public static float WordSize(float size) => S(Flat ? size * 1.22f : size);

    /// The face figures are set in: mono, but Windows' own (its figures are all as wide) in EDITOR_V5.
    public static ImFontPtr Figures => Flat ? Regular : Mono;

    /// A key standing up out of its panel (or, sunk, let into it): its fill, and a line of light and of shade round it.
    public static void Bevel(ImDrawListPtr list, float2 min, float2 max, Rgba? fill, bool sunk, float alpha = 1f)
    {
        (min, max) = (new float2(MathF.Round(min.X), MathF.Round(min.Y)), new float2(MathF.Round(max.X), MathF.Round(max.Y)));
        if (fill is { } colour)
            list.AddRectFilled(min, max, colour.Fade(alpha));
        if (Flat)
        {
            list.AddRect(min, max, (sunk ? StrokeStrong : BevelLight).Fade(alpha), 0f, ImDrawFlags.None, MathF.Max(1f, MathF.Floor(Scale)));
            return;
        }

        var (lit, shaded) = sunk ? (BevelDark.Fade(alpha), BevelLight.Fade(alpha)) : (BevelLight.Fade(alpha), BevelDark.Fade(alpha));
        var line = MathF.Max(1f, MathF.Floor(Scale));
        list.AddRectFilled(new float2(min.X, max.Y - line), max, shaded);
        list.AddRectFilled(new float2(max.X - line, min.Y), max, shaded);
        list.AddRectFilled(min, new float2(max.X - line, min.Y + line), lit);
        list.AddRectFilled(min, new float2(min.X + line, max.Y - line), lit);
    }

    /// Whether what's drawn is EDITOR_V4's: keys, wells and plates.
    public static bool Keys => Editor && !LegacyEditor;

    /// The interface scale: 1 at 1080 lines, so the menus read the same on any screen.
    public static float Scale { get; set; } = 1f;

    public static float S(float v) => v * Scale;

    /// One of a choice's buttons, lit in its colour when it's the one chosen.
    public static bool Segment(string label, bool on, float2 size, Rgba color)
    {
        if (Keys)
            return KeyButton(label, on, size);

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

    /// EDITOR_V4's: a key, standing up, or let in with its name in the accent while it's on.
    public static bool KeyButton(string label, bool on, float2 size)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, (Flat ? on ? Selection : Well : on ? Well : Raised).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, (Flat && on ? Selection : on ? Well : Flat ? Raised : RaisedHover).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Well.Float4);
        ImGui.PushStyleColor(ImGuiCol.Text, (Flat ? on ? Text : TextDim : on ? Accent : Text).Float4);
        var pressed = ImGui.Button(label, size);
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar();
        Bevel(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), null, on || ImGui.IsItemActive(), ImGui.GetStyle().Alpha);
        return pressed;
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

    /// A row of a list down a panel's side (a page, a kind): its name, room either side, as wide as there is; lit under the pointer,
    /// and while it's the one picked, the selection's fill with a bar of the accent down its left. Whether it's clicked.
    public static bool ListRow(string id, string label, bool picked)
    {
        var height = S(26f);
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = ImGui.InvisibleButton(id, new float2(MathF.Max(width, 1f), height));
        var hovered = ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        var max = at + new float2(width, height);
        if (picked)
            list.AddRectFilled(at, max, Selection);
        else if (hovered)
            list.AddRectFilled(at, max, Selection.Fade(0.45f));
        if (picked)
            list.AddRectFilled(at, new float2(at.X + S(3f), max.Y), Accent);
        list.AddText(new float2(at.X + S(12f), at.Y + (height - ImGui.GetTextLineHeight()) * 0.5f), picked || hovered ? Text : TextDim, label);
        return clicked;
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
