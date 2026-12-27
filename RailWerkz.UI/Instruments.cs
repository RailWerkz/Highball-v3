using System.Globalization;
using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// A dash's parts, in the theme: round gauges, keys, a handle's notches and its slot standing up, warning lamps and bars. Each is
/// put just where it's told (screen pixels), its lines and type made k times their size at 1080 lines.
public static class Instruments
{
    /// A gauge's hand: what it points at, its colour, and how wide it is at its hub.
    public readonly record struct Hand(double Value, Rgba Colour, float Width = 6f);

    /// Part of a gauge's scale, marked in a colour.
    public readonly record struct Zone(double From, double To, Rgba Colour);

    /// A gauge's scale: its ends, how far between its figures, how many ticks to each of those, and how a figure's written.
    public readonly record struct Scale(double Low, double High, double Step, int Ticks = 2, bool Unsigned = false);

    /// Words, figures and headings: the faces a dash is lettered in.
    public static void Words(ImDrawListPtr draw, float size, float2 at, Rgba colour, string text, Align align = Align.Left) =>
        Canvas.Text(draw, WordFont, size, at, colour, text, align);

    public static void Figures(ImDrawListPtr draw, float size, float2 at, Rgba colour, string text, Align align = Align.Left, bool bold = false) =>
        Canvas.Text(draw, bold ? MonoBold : Mono, size, at, colour, text, align);

    /// A round gauge about its middle, so wide: its scale three quarters of the way round from the lower left, its zones along it, its
    /// name and (given) its figure and units under its hub, then its hands, the last on top.
    public static void Dial(ImDrawListPtr draw, float2 middle, float width, float k, Scale scale, ReadOnlySpan<Hand> hands, ReadOnlySpan<Zone> zones,
        string name, string figure, string units, Rgba? figureColour = null)
    {
        var u = width / 200f;
        var type = Math.Clamp(width / k * 0.068f, 11f, 20f) * k;
        draw.AddCircleFilled(middle, 98.5f * u, BevelDark, 96);
        draw.AddCircleFilled(middle, 97f * u, Raised, 96);
        draw.AddCircle(middle, 97f * u, BevelLight, 96, k);
        draw.AddCircleFilled(middle, 90f * u, Well, 96);
        draw.AddCircle(middle, 90f * u, BevelDark, 96, k);
        Arc(draw, middle, 84f * u, 0f, 1f, StrokeStrong, 1.2f * u);
        foreach (var zone in zones)
            Arc(draw, middle, 81f * u, Share(scale, zone.From), Share(scale, zone.To), zone.Colour, 6f * u);

        // (How much room its lowest and highest figures leave between them for its own, either side of its middle.)
        var room = float.MaxValue;
        var ticks = (int)Math.Round((scale.High - scale.Low) / scale.Step * scale.Ticks);
        for (var i = 0; i <= ticks; i++)
        {
            var value = scale.Low + i * scale.Step / scale.Ticks;
            var (main, way) = (i % scale.Ticks == 0, Way(Share(scale, value)));
            draw.AddLine(middle + way * (84f * u), middle + way * ((main ? 72f : 77f) * u), main ? Text : TextDim, (main ? 2.4f : 1.3f) * u);
            if (!main)
                continue;
            var words = (scale.Unsigned ? Math.Abs(value) : value).ToString("0", CultureInfo.InvariantCulture);
            var size = Canvas.TextSize(Mono, type, words);
            // (A long figure further in, clear of its tick and the zones.)
            var reach = MathF.Abs(way.X) * size.X * 0.5f + MathF.Abs(way.Y) * type * 0.36f;
            var at = way * MathF.Min(59f * u, 71f * u - reach);
            if (i == 0 || i == ticks)
                room = MathF.Min(room, MathF.Abs(at.X) - size.X * 0.5f);
            draw.AddText(Mono, type, middle + at - size * 0.5f, Text, words);
        }

        // (Each written about its own line, whatever its face.)
        void Under(ImFontPtr font, float size, float down, Rgba colour, string text)
        {
            var box = Canvas.TextSize(font, size, text);
            draw.AddText(font, size, new float2(middle.X - box.X * 0.5f, middle.Y + down * u - box.Y * 0.5f), colour, text);
        }

        // (Where three figures wouldn't go between the scale's ends, they're smaller and lower.)
        var figured = figure.Length > 0;
        var tight = figured && Canvas.TextSize(MonoBold, type * 1.75f, "000").X * 0.5f > room + 2f * k;
        if (name.Length > 0)
            Under(PlateFont, MathF.Max(13f * k, type * 1.12f) * HeadingScale, tight ? 21f : figured ? 25f : 29f, TextDim, name);
        if (figured)
            Under(MonoBold, type * (tight ? 1.35f : 1.75f), tight ? 57f : 49f, figureColour ?? Text, figure);
        if (units.Length > 0)
            Under(Mono, MathF.Max(11f * k, type * 0.85f), tight ? 76f : figured ? 71f : 53f, TextDim, units);
        Hands(draw, middle, width, k, scale, hands);
    }

    /// A gauge's hands and its hub, over all that's written on it.
    private static void Hands(ImDrawListPtr draw, float2 middle, float width, float k, Scale scale, ReadOnlySpan<Hand> hands)
    {
        var u = width / 200f;
        foreach (var hand in hands)
        {
            var way = Way(Share(scale, hand.Value));
            var side = new float2(-way.Y, way.X) * (hand.Width / 1.2f * u);
            var (tip, tail) = (middle + way * (78f * u), middle - way * (16f * u));
            // (Each wound clockwise, as ImGui smooths an edge.)
            draw.AddTriangleFilled(middle - side, tip, middle + side, hand.Colour);
            draw.AddTriangleFilled(middle + side, tail, middle - side, hand.Colour);
        }

        draw.AddCircleFilled(middle, 8.5f * u, Raised, 24);
        draw.AddCircle(middle, 8.5f * u, BevelLight, 24, k);
    }

    /// A duplex air gauge about its middle, so wide: 0 to 160 psi, its white hand and its red, each with its name and figure under it.
    public static void AirDial(ImDrawListPtr draw, float2 middle, float width, float k, string white, double first, string red, double second)
    {
        Dial(draw, middle, width, k, new Scale(0.0, 160.0, 40.0, 4), [new Hand(second, Stop, 5f), new Hand(first, Text, 5f)], [], "Air", "", "psi");
        var (a, b) = (string.Create(CultureInfo.InvariantCulture, $"{white} {first:0}"), string.Create(CultureInfo.InvariantCulture, $"{red} {second:0}"));
        var (wide, gap) = (Canvas.TextSize(Mono, 14f * k, a).X, 16f * k);
        var x = middle.X - (wide + gap + Canvas.TextSize(Mono, 14f * k, b).X) * 0.5f;
        Figures(draw, 14f * k, new float2(x, middle.Y + width * 0.5f + 5f * k), Text, a);
        Figures(draw, 14f * k, new float2(x + wide + gap, middle.Y + width * 0.5f + 5f * k), Stop, b);
    }

    /// The same, small, with all it says inside it: each hand's name in its colour, its figure under that, and the units under both.
    public static void SmallAirDial(ImDrawListPtr draw, float2 middle, float width, float k, string white, double first, string red, double second)
    {
        var scale = new Scale(0.0, 160.0, 40.0);
        Dial(draw, middle, width, k, scale, [], [], "", "", "");
        var u = width / 200f;
        void Put(ImFontPtr font, float size, float across, float down, Rgba colour, string text)
        {
            var box = Canvas.TextSize(font, size * k, text);
            draw.AddText(font, size * k, middle + new float2(across, down) * u - box * 0.5f, colour, text);
        }

        foreach (var (across, colour, name, value) in new[] { (-20f, Text, white, first), (20f, Stop, red, second) })
        {
            Put(PlateFont, 13f * HeadingScale, across, 25f, colour, name);
            Put(MonoBold, 13f, across, 57f, colour, value.ToString("0", CultureInfo.InvariantCulture));
        }

        Put(Mono, 11f, 0f, 76f, TextDim, "psi");
        Hands(draw, middle, width, k, scale, [new Hand(second, Stop, 6f), new Hand(first, Text, 6f)]);
    }

    /// How far along a scale a value is (0 to 1, held at its ends), and which way round the dial that is.
    private static float Share(Scale scale, double value) => (float)Math.Clamp((value - scale.Low) / (scale.High - scale.Low), 0.0, 1.0);

    private static float2 Way(float share)
    {
        var (sin, cos) = MathF.SinCos((135f + 270f * share) * MathF.PI / 180f);
        return new float2(cos, sin);
    }

    private static void Arc(ImDrawListPtr draw, float2 middle, float radius, float from, float to, Rgba colour, float width)
    {
        if (to <= from)
            return;
        var pieces = Math.Max((int)MathF.Ceiling((to - from) * 64f), 1);
        for (var i = 0; i <= pieces; i++)
            draw.PathLineTo(middle + Way(from + (to - from) * i / pieces) * radius);
        draw.PathStroke(colour, ImDrawFlags.None, width);
    }

    /// A key, standing up, or let in with its name in the accent while it's on; danger, filled in the stop colour. Whether it's clicked
    /// (ImGui's own last item, after it, is the key).
    public static bool Key(ImDrawListPtr draw, string id, string words, float2 min, float2 max, float k, bool on, bool danger = false, float type = 15f,
        KeyLook look = KeyLook.Plain)
    {
        ImGui.SetCursorScreenPos(min);
        var pressed = ImGui.InvisibleButton(id, max - min);
        var (held, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        // (Not to be pressed (ImGui's own disabling, which fades it): standing as it was, its name faint.)
        var off = ImGui.GetStyle().Alpha < 0.99f;
        var primary = look == KeyLook.Primary && !off;
        var fill = danger ? hovered && !on ? Rgba.Lerp(Stop, Rgba.White, 0.12f) : Stop : on || held ? Well
            : primary ? hovered ? Rgba.Lerp(Accent, Rgba.White, 0.18f) : Accent : hovered ? RaisedHover : Raised;
        Bevel(draw, min, max, fill, on || held);
        Centred(draw, WordFont, type * k, min, max, danger ? OnStop : off ? on ? TextDim : TextFaint : on || held && primary ? Accent : primary ? OnAccent
            : look == KeyLook.Go ? Clear : look == KeyLook.Cold ? Info : Text, words);
        return pressed;
    }

    /// A page's name, filled in the accent while it's the one shown: whether it's clicked.
    public static bool Tab(ImDrawListPtr draw, string id, string words, float2 min, float2 max, float k, bool on)
    {
        ImGui.SetCursorScreenPos(min);
        var pressed = ImGui.InvisibleButton(id, max - min);
        var hovered = ImGui.IsItemHovered();
        Bevel(draw, min, max, on ? Accent : hovered ? RaisedHover : Raised, false);
        Centred(draw, PlateFont, 16.5f * k * HeadingScale, min, max, on ? OnAccent : hovered ? Text : TextDim, words);
        return pressed;
    }

    /// Tabs one after another from here, each as wide as its name: the one it's on now, and how far across they reach.
    public static (int On, float Right) Tabs(ImDrawListPtr draw, string id, int on, float2 at, float k, params ReadOnlySpan<string> names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var wide = MathF.Round(Canvas.TextSize(PlateFont, 16.5f * k * HeadingScale, names[i]).X + 36f * k);
            if (Tab(draw, $"##{id}{i}", names[i], at, at + new float2(wide, 32f * k), k, on == i))
                on = i;
            at.X += wide + 3f * k;
        }

        return (on, at.X);
    }

    /// A list's row: its name and a figure at its right, filled in the accent while it's the one picked.
    public static void Row(ImDrawListPtr draw, float2 min, float2 max, float k, bool on, bool hovered, string name, string? figure = null)
    {
        if (on || hovered)
            draw.AddRectFilled(min + new float2(0f, k), max - new float2(0f, k), on ? Accent : Raised);
        var (type, middle) = (15f * k, (min.Y + max.Y) * 0.5f);
        var right = max.X - 12f * k;
        if (figure is { Length: > 0 })
        {
            var box = Canvas.TextSize(Mono, 14f * k, figure);
            right -= box.X;
            draw.AddText(Mono, 14f * k, new float2(right, middle - box.Y * 0.5f), on ? OnAccent : TextDim, figure);
            right -= 10f * k;
        }

        Clipped(draw, WordFont, type, new float2(min.X + 12f * k, middle - Canvas.TextSize(WordFont, type, name).Y * 0.5f), right, on ? OnAccent : Text, name);
    }

    /// Words cut off where there's no more room for them.
    public static void Clipped(ImDrawListPtr draw, ImFontPtr font, float size, float2 at, float right, Rgba colour, string words)
    {
        draw.PushClipRect(new float2(at.X, at.Y - size), new float2(MathF.Max(right, at.X), at.Y + size * 2f), true);
        draw.AddText(font, size, at, colour, words);
        draw.PopClipRect();
    }

    /// A box to tick, its words beside it: whether it's clicked, and how far across it reaches.
    public static (bool Clicked, float Right) Tick(ImDrawListPtr draw, string id, string words, bool on, float2 at, float k)
    {
        var (side, type) = (20f * k, 15f * k);
        var wide = side + 10f * k + Canvas.TextSize(WordFont, type, words).X;
        ImGui.SetCursorScreenPos(at);
        var pressed = ImGui.InvisibleButton(id, new float2(wide, 24f * k));
        var min = at + new float2(0f, 2f * k);
        Bevel(draw, min, min + new float2(side, side), ImGui.IsItemHovered() ? Raised : Well, true);
        if (on)
        {
            draw.AddLine(min + new float2(5f, 10f) * k, min + new float2(8.5f, 14f) * k, Accent, 2.4f * k);
            draw.AddLine(min + new float2(8.5f, 14f) * k, min + new float2(15f, 6f) * k, Accent, 2.4f * k);
        }

        draw.AddText(WordFont, type, new float2(at.X + side + 10f * k, at.Y + 12f * k - Canvas.TextSize(WordFont, type, words).Y * 0.5f), Text, words);
        return (pressed, at.X + wide);
    }

    /// A box to type in, let into the panel, saying what it's for (hint) while it's empty: whether what's typed was entered, or clicked
    /// away from. all: all of it's picked as it's clicked in.
    public static bool Box(ImDrawListPtr draw, string id, ImInputString buffer, float2 min, float2 max, float k, string hint = "", bool digits = false, bool all = false)
    {
        PushBox(max.Y - min.Y, k);
        ImGui.SetCursorScreenPos(min);
        ImGui.SetNextItemWidth(max.X - min.X);
        ImGui.InputTextWithHint(id, hint, buffer, (all ? ImGuiInputTextFlags.AutoSelectAll : 0) | (digits ? ImGuiInputTextFlags.CharsDecimal : 0), null, IntPtr.Zero);
        var entered = ImGui.IsItemDeactivatedAfterEdit();
        PopBox();
        Bevel(draw, min, max, null, true);
        return entered;
    }

    /// A choice from a list, let into the panel, what's picked now shown in it; opened, what's listed (ImGui's own Selectables),
    /// put away by Escape.
    public static void Drop(ImDrawListPtr draw, string id, string shown, float2 min, float2 max, float k, Action listed)
    {
        PushBox(max.Y - min.Y, k);
        ImGui.SetCursorScreenPos(min);
        ImGui.SetNextItemWidth(max.X - min.X);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(MathF.Round(8f * k), MathF.Round(8f * k)));
        if (ImGui.BeginCombo(id, shown, ImGuiComboFlags.NoArrowButton | ImGuiComboFlags.HeightLarge))
        {
            listed();
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                ImGui.CloseCurrentPopup();
            ImGui.EndCombo();
        }

        ImGui.PopStyleVar();
        PopBox();
        Bevel(draw, min, max, null, true);
        var tip = new float2(max.X - 16f * k, (min.Y + max.Y) * 0.5f + 3f * k);
        draw.AddTriangleFilled(tip - new float2(5f * k, 6f * k), tip + new float2(5f * k, -6f * k), tip, TextDim);
    }

    /// What's typed or picked in, let into the panel.
    private static void PushBox(float tall, float k)
    {
        ImGui.PushFont(Mono, 14f * k);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(10f * k, (tall - ImGui.GetTextLineHeight()) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Well.Float4);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Well.Float4);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Well.Float4);
    }

    private static void PopBox()
    {
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar(3);
        ImGui.PopFont();
    }

    /// What's written on the stop colour.
    private static readonly Rgba OnStop = Rgba.Hex(0x1A0808);

    private static void Centred(ImDrawListPtr draw, ImFontPtr font, float size, float2 min, float2 max, Rgba colour, string words)
    {
        var box = Canvas.TextSize(font, size, words);
        draw.AddText(font, size, (min + max - box) * 0.5f, colour, words);
    }

    /// A handle set in notches, standing: a cell for each, the first at the foot, those below its place part lit and its place lit.
    /// Clicked or dragged over, it goes to the cell under the pointer; the wheel over it steps it. Its place, changed or not.
    public static int Notches(ImDrawListPtr draw, string id, int place, string[] names, float2 min, float2 max, float k)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton(id, max - min);
        var (held, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        WidgetSounds.Quiet();
        var (was, most, pointer) = (place, names.Length - 1, ImGui.GetIO().MousePos);
        var gap = 2f * k;
        var cell = (max.Y - min.Y + gap) / names.Length;
        var under = Math.Clamp((int)MathF.Floor((max.Y + gap * 0.5f - pointer.Y) / cell), 0, most);
        if (held)
            place = under;
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            place = Math.Clamp(place + Math.Sign(wheel), 0, most);
        if (place != was)
            Sfx.Slider();
        for (var i = 0; i <= most; i++)
        {
            var bottom = max.Y - i * cell;
            var (a, b) = (new float2(min.X, bottom - cell + gap), new float2(max.X, bottom));
            Notch(draw, names[i], i, place, hovered && i == under, a, b, k);
        }

        return place;
    }

    /// One of a handle's notches: lit where it's set, part lit below that.
    internal static void Notch(ImDrawListPtr draw, string name, int at, int place, bool hovered, float2 min, float2 max, float k)
    {
        Bevel(draw, min, max, at == place ? Accent : at < place ? Rgba.Lerp(Accent, Well, 0.62f) : hovered ? RaisedHover : Raised, false);
        Centred(draw, at == place ? MonoBold : Mono, 13f * k, min, max, at == place ? OnAccent : at < place ? Text : TextDim, name);
    }

    /// A brake handle's slot, standing: its handle so far up it (0 at the foot, 1 at the head), its named places beside it. Clicked or
    /// dragged, the handle goes there; the wheel over it moves it a tenth. Where it is, changed or not.
    public static float Lever(ImDrawListPtr draw, string id, float at, ReadOnlySpan<(float At, string Name)> places, float2 min, float2 max, float k)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton(id, max - min);
        var (held, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        WidgetSounds.Quiet();
        var (was, half) = (at, 10f * k);
        var travel = max.Y - min.Y - half * 2f;
        if (held)
            at = Math.Clamp((max.Y - half - ImGui.GetIO().MousePos.Y) / travel, 0f, 1f);
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            at = Math.Clamp(MathF.Round(at * 10f + MathF.Sign(wheel)) / 10f, 0f, 1f);
        if (MathF.Round(was * 10f) != MathF.Round(at * 10f))
            Sfx.Slider();

        var y = max.Y - half - travel * at;
        var (left, right) = (min.X + 7f * k, min.X + 21f * k);
        Bevel(draw, new float2(left, min.Y), new float2(right, max.Y), Well, true);
        if (at > 0f)
            draw.AddRectFilled(new float2(left + k, y), new float2(right - k, max.Y - k), Rgba.Lerp(Accent, Well, 0.45f));
        foreach (var (place, name) in places)
        {
            var line = MathF.Round(max.Y - half - travel * place);
            draw.AddRectFilled(new float2(min.X + 30f * k, line), new float2(min.X + 35f * k, line + MathF.Max(1f, MathF.Floor(k))), TextDim);
            Words(draw, 12.5f * k, new float2(min.X + 39f * k, line - Canvas.TextSize(WordFont, 12.5f * k, name).Y * 0.5f), TextDim, name);
        }

        Bevel(draw, new float2(min.X - k, y - half), new float2(min.X + 29f * k, y + half), held || hovered ? Rgba.Lerp(Accent, Rgba.White, 0.18f) : Accent, false);
        return at;
    }

    /// A handle in a narrow slot, standing, a tick at each of its places and some of them named: set in notches (snaps), it goes to the
    /// place nearest the pointer, and the wheel over it steps it; else it goes anywhere, the wheel moving it a tenth. Where it is (0 at
    /// the foot, 1 at the head), changed or not.
    public static float Slot(ImDrawListPtr draw, string id, float at, ReadOnlySpan<(float At, string Name)> places, bool snaps, float2 min, float2 max, float k)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton(id, max - min);
        var (held, hovered) = (ImGui.IsItemActive(), ImGui.IsItemHovered());
        WidgetSounds.Quiet();
        var (was, half) = (at, 7f * k);
        var travel = max.Y - min.Y - half * 2f;
        var steps = snaps ? places.Length - 1 : 10;
        if (held)
        {
            at = Math.Clamp((max.Y - half - ImGui.GetIO().MousePos.Y) / travel, 0f, 1f);
            if (snaps)
                at = MathF.Round(at * steps) / steps;
        }
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            at = Math.Clamp((MathF.Round(at * steps) + MathF.Sign(wheel)) / steps, 0f, 1f);
        if (MathF.Round(was * steps) != MathF.Round(at * steps))
            Sfx.Slider();

        var y = max.Y - half - travel * at;
        var (left, right) = (min.X + 7f * k, min.X + 19f * k);
        Bevel(draw, new float2(left, min.Y), new float2(right, max.Y), Well, true);
        if (at > 0f)
            draw.AddRectFilled(new float2(left + k, y), new float2(right - k, max.Y - k), Rgba.Lerp(Accent, Well, 0.45f));
        foreach (var (place, name) in places)
        {
            var line = MathF.Round(max.Y - half - travel * place);
            draw.AddRectFilled(new float2(min.X + 32f * k, line), new float2(min.X + (name.Length > 0 ? 40f : 37f) * k, line + MathF.Max(1f, MathF.Floor(k))), TextDim);
            if (name.Length > 0)
                Figures(draw, 11f * k, new float2(min.X + 43f * k, line - Canvas.TextSize(Mono, 11f * k, name).Y * 0.5f), TextDim, name);
        }

        Bevel(draw, new float2(min.X, y - half), new float2(min.X + 26f * k, y + half), held || hovered ? Rgba.Lerp(Accent, Rgba.White, 0.18f) : Accent, false);
        return at;
    }

    /// A warning lamp: dark, or lit in its colour; the stop colour fills it.
    public static void Lamp(ImDrawListPtr draw, string name, Rgba? lit, float2 min, float2 max, float k, float size = 14f)
    {
        var stop = lit is { } c && c == Stop;
        draw.AddRectFilled(min, max, stop ? Stop : Well);
        var colour = stop ? OnStop : lit ?? TextFaint;
        var (type, square, gap) = (size * k, 8f * k, 7f * k);
        var box = Canvas.TextSize(WordFont, type, name);
        var x = (min.X + max.X - box.X - square - gap) * 0.5f;
        var middle = (min.Y + max.Y) * 0.5f;
        draw.AddRectFilled(new float2(x, middle - square * 0.5f), new float2(x + square, middle + square * 0.5f), lit is null ? Raised : colour);
        draw.AddText(WordFont, type, new float2(x + square + gap, middle - box.Y * 0.5f), colour, name);
    }

    /// A reading: its name and its figure, and under them a bar let into the panel, filled from its left as far as the share (0 to 1);
    /// or, both ways, from its middle (-1 to 1), a mark there.
    public static void Bar(ImDrawListPtr draw, string name, string figure, double share, Rgba colour, float2 at, float width, float k, bool bothWays = false, Rgba? figureColour = null, float size = 14f)
    {
        Words(draw, size * k, at, TextDim, name);
        Figures(draw, (size - 0.5f) * k, at + new float2(width, k), figureColour ?? Text, figure, Align.Right);
        var (min, max) = (at + new float2(0f, size * 1.5f * k), at + new float2(width, size * 1.5f * k + size * 0.64f * k));
        Bevel(draw, min, max, Well, true);
        var (inside, from) = (width - 2f * k, bothWays ? 0.5f : 0f);
        var to = bothWays ? 0.5f + 0.5f * (float)Math.Clamp(share, -1.0, 1.0) : (float)Math.Clamp(share, 0.0, 1.0);
        if (to != from)
            draw.AddRectFilled(new float2(min.X + k + inside * MathF.Min(from, to), min.Y + k), new float2(min.X + k + inside * MathF.Max(from, to), max.Y - k), colour);
        if (bothWays)
            draw.AddRectFilled(new float2(min.X + width * 0.5f - k, min.Y - 3f * k), new float2(min.X + width * 0.5f + k, max.Y + 3f * k), Text);
    }
}
