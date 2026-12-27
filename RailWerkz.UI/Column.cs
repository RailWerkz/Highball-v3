using System.Globalization;
using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// How a key stands out: plain; the one thing a page is for (filled in the accent); starting something up (its name in the clear
/// colour), or cold (in the info colour); or doing away with something (filled in the stop colour).
public enum KeyLook { Plain, Primary, Go, Cold, Danger }

/// One of a row's keys: its name, whether it's on (let in), whether it can be pressed, how it stands out, and what's said over
/// it with the pointer on it (why it can't be pressed).
public readonly record struct KeyOf(string Words, bool On = false, bool Enabled = true, KeyLook Look = KeyLook.Plain, string? Tip = null);

/// A page's parts one under another, in the theme, k times their size at 1080 lines: headings, readings, rows of keys, and rows with a
/// name on the left and a choice, a box or a slider on the right. Y is how far down it's come.
public sealed class Column(ImDrawListPtr draw, float2 at, float width, float k)
{
    /// How tall a key or a box is, and how far down the page the next row starts.
    public const float Tall = 28f, Pitch = 32f;

    /// How wide a row's name is where something to work follows it.
    public float Named { get; init; } = 104f;

    /// How much too long the page was for its room when last drawn, taken off its lists; and how much they've given up so far (List).
    public float Less { get; init; }
    public float Given { get; private set; }

    public float Width => width;

    public float Y { get; set; } = at.Y;
    public float X => at.X;
    private bool _begun;

    public void Space(float height) => Y += height * k;

    /// Two columns side by side from here, the page going on under the longer.
    public void Pair(Action<Column> left, Action<Column> right)
    {
        var gap = 24f * k;
        var half = (width - gap) * 0.5f;
        var (a, b) = (new Column(draw, new float2(at.X, Y), half, k), new Column(draw, new float2(at.X + half + gap, Y), half, k));
        left(a);
        right(b);
        Y = MathF.Max(a.Y, b.Y);
        _begun = true;
    }

    /// A column of its own in the rest of the page's width from here, so far in and down; the page itself stays where it is.
    public Column Beside(float right, float down)
    {
        _begun = true;
        return new Column(draw, new float2(at.X + right * k, Y + down * k), width - right * k, k);
    }

    /// A heading, room over it but at the top.
    public void Heading(string words)
    {
        if (_begun)
            Y += 9f * k;
        _begun = true;
        draw.AddText(PlateFont, 16.5f * k * HeadingScale, new float2(at.X, Y), Accent, words);
        Y += 22f * k;
    }

    /// The same, with what it stands at on the right.
    public void Heading(string words, string figure, Rgba colour)
    {
        Heading(words);
        Instruments.Figures(draw, 14f * k, new float2(at.X + width, Y - 19.5f * k), colour, figure, Align.Right);
    }

    /// What it all comes to, large, with a figure on the right.
    public void State(string words, Rgba colour, string figure)
    {
        _begun = true;
        var type = 21f * k * HeadingScale;
        draw.AddText(PlateFont, type, new float2(at.X, Y), colour, words);
        Instruments.Figures(draw, 14f * k, new float2(at.X + width, Y + 6f * k), Text, figure, Align.Right);
        Y += 29f * k;
    }

    /// The name of what's under it: dim, or in full for one of a pair.
    public void Label(string words, bool bright = false)
    {
        _begun = true;
        Instruments.Words(draw, 14f * k, new float2(at.X, Y + 2f * k), bright ? Text : TextDim, words);
        Y += 21f * k;
    }

    /// A reading: its name, dim, and its figure on the right.
    public void Reading(string name, string figure, Rgba? colour = null)
    {
        _begun = true;
        Instruments.Words(draw, 14f * k, new float2(at.X, Y + 1.5f * k), TextDim, name);
        Instruments.Figures(draw, 14f * k, new float2(at.X + width, Y + k), colour ?? Text, figure, Align.Right);
        Y += 22f * k;
    }

    /// A row of keys, as wide as each other: which was pressed (-1, none).
    public int Keys(string id, params ReadOnlySpan<KeyOf> keys) => KeysIn(id, at.X, width, keys);

    /// The same, after a name.
    public int Keys(string name, string id, params ReadOnlySpan<KeyOf> keys)
    {
        Name(name);
        return KeysIn(id, at.X + Named * k, width - Named * k, keys);
    }

    private int KeysIn(string id, float left, float across, ReadOnlySpan<KeyOf> keys)
    {
        _begun = true;
        var (pressed, gap) = (-1, 3f * k);
        var each = (across + gap) / keys.Length;
        for (var i = 0; i < keys.Length; i++)
        {
            ImGui.BeginDisabled(!keys[i].Enabled);
            if (Instruments.Key(draw, $"##{id}{i}", keys[i].Words, new float2(left + i * each, Y), new float2(left + (i + 1) * each - gap, Y + Tall * k), k, keys[i].On, keys[i].Look == KeyLook.Danger, look: keys[i].Look))
                pressed = i;
            var over = keys[i].Tip is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            ImGui.EndDisabled();
            if (over)
                ImGui.SetTooltip(keys[i].Tip!);
        }

        Y += Pitch * k;
        return pressed;
    }

    private void Name(string name) => Instruments.Words(draw, 14f * k, new float2(at.X, Y + 6f * k), TextDim, name);

    /// Its pages' names across it, the one it's on filled in the accent: the one it's on now.
    public int Tabs(string id, int on, params ReadOnlySpan<string> names)
    {
        _begun = true;
        var gap = 3f * k;
        var each = (width + gap) / names.Length;
        for (var i = 0; i < names.Length; i++)
            if (Instruments.Tab(draw, $"##{id}{i}", names[i], new float2(at.X + i * each, Y), new float2(at.X + (i + 1) * each - gap, Y + 32f * k), k, on == i))
                on = i;
        Y += 41f * k;
        return on;
    }

    /// A box to type in, across the page (short of its right by so much, for a key beside it: KeyAt), saying what it's for while it's empty.
    public bool Box(string id, ImInputString buffer, string hint, float shortBy = 0f)
    {
        _begun = true;
        var entered = Instruments.Box(draw, $"##{id}", buffer, new float2(at.X, Y), new float2(at.X + width - shortBy * k, Y + Tall * k), k, hint);
        Y += 33f * k;
        return entered;
    }

    /// A key at the right of the row just drawn, so wide.
    public bool KeyBeside(string id, string words, float wide, bool enabled = true)
    {
        ImGui.BeginDisabled(!enabled);
        var pressed = Instruments.Key(draw, $"##{id}", words, new float2(at.X + width - wide * k, Y - 33f * k), new float2(at.X + width, Y - 5f * k), k, false);
        ImGui.EndDisabled();
        return pressed && enabled;
    }

    /// Words on as many lines as they take.
    public void Said(string words, Rgba colour)
    {
        _begun = true;
        ImGui.PushFont(WordFont, 14f * k);
        ImGui.SetCursorScreenPos(new float2(at.X, Y));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextColored(colour.Float4, words.Replace("%", "%%"));
        ImGui.PopTextWrapPos();
        Y = ImGui.GetItemRectMax().Y + 6f * k;
        ImGui.PopFont();
    }

    /// A list let into the page, so tall (less where the page hasn't the room: Less), scrolled where it's longer: each row's name, and a
    /// figure at its right. Which was clicked (-1, none), and whether twice; on: the one picked, brought into sight if it's to be.
    public (int Row, bool Twice) List(string id, float tall, int count, Func<int, string> name, Func<int, string>? figure, int on, bool reveal = false)
    {
        _begun = true;
        var given = Math.Clamp(Less, 0f, MathF.Max(tall - 112f, 0f));
        Given += given;
        var (min, max) = (new float2(at.X, Y), new float2(at.X + width, Y + (tall - given) * k));
        Bevel(draw, min, max, Well, true);
        var picked = (-1, false);
        ImGui.SetCursorScreenPos(min + new float2(k, k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        if (ImGui.BeginChild($"##{id}", max - min - new float2(2f * k, 2f * k)))
        {
            var list = ImGui.GetWindowDrawList();
            var from = ImGui.GetCursorScreenPos();
            var (wide, row) = (ImGui.GetContentRegionAvail().X, 30f * k);
            var (first, last) = (Math.Max((int)(ImGui.GetScrollY() / row), 0), Math.Min((int)((ImGui.GetScrollY() + max.Y - min.Y) / row) + 1, count));
            for (var i = first; i < last; i++)
            {
                var (a, b) = (from + new float2(0f, i * row), from + new float2(wide, (i + 1) * row));
                ImGui.SetCursorScreenPos(a);
                if (ImGui.InvisibleButton($"##row{i}", b - a))
                    picked = (i, picked.Item2);
                if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    picked = (i, true);
                Instruments.Row(list, a, b, k, i == on, ImGui.IsItemHovered(), name(i), figure?.Invoke(i));
            }

            ImGui.SetCursorScreenPos(from + new float2(0f, MathF.Max(count * row - 1f, 0f)));
            ImGui.Dummy(new float2(1f, 1f));
            if (reveal && on >= 0)
                ImGui.SetScrollY(MathF.Max(on * row - (max.Y - min.Y - row) * 0.5f, 0f));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        Y = max.Y + 6f * k;
        return picked;
    }

    /// A choice from a list, after its name: which was picked (-1, none). shown: what's picked now.
    public int Drop(string name, string id, string shown, int count, Func<int, string> words, int now)
    {
        Name(name);
        var picked = -1;
        Instruments.Drop(draw, $"##{id}", shown, new float2(at.X + Named * k, Y), new float2(at.X + width, Y + Tall * k), k, () =>
        {
            for (var i = 0; i < count; i++)
                if (ImGui.Selectable($"{words(i)}##{id}{i}", i == now))
                    picked = i;
        });
        Y += Pitch * k;
        return picked;
    }

    /// A box to type in, after its name: whether what's typed was entered, or clicked away from.
    public bool Field(string name, string id, ImInputString buffer, bool digits = false)
    {
        Name(name);
        var entered = Instruments.Box(draw, $"##{id}", buffer, new float2(at.X + Named * k, Y), new float2(at.X + width, Y + Tall * k), k, digits: digits, all: true);
        Y += Pitch * k;
        return entered;
    }

    /// A count stepped down or up by a key either side of it, after its name: -1, 0 or +1.
    public int Step(string name, string id, string shown)
    {
        Name(name);
        var (left, right, key) = (at.X + Named * k, at.X + width, 40f * k);
        var by = Instruments.Key(draw, $"##{id}less", "-", new float2(left, Y), new float2(left + key, Y + Tall * k), k, false) ? -1 : 0;
        if (Instruments.Key(draw, $"##{id}more", "+", new float2(right - key, Y), new float2(right, Y + Tall * k), k, false))
            by = 1;
        Instruments.Figures(draw, 14f * k, new float2((left + right) * 0.5f, Y + 6f * k), Text, shown, Align.Center);
        Y += Pitch * k;
        return by;
    }

    /// A share (0 to 1) set along a slot, after its name, its figure at the right: where it is, changed or not. Clicked or dragged, it
    /// goes there; the wheel over it moves it a twentieth.
    public float Slide(string name, string id, float value, Func<float, string> show)
    {
        Name(name);
        var (left, right, middle) = (at.X + (Named + 6f) * k, at.X + width - 68f * k, Y + 14f * k);
        ImGui.SetCursorScreenPos(new float2(left - 6f * k, Y));
        ImGui.InvisibleButton($"##{id}", new float2(right - left + 12f * k, Tall * k));
        ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
        var (held, hovered, was) = (ImGui.IsItemActive(), ImGui.IsItemHovered(), value);
        var off = ImGui.GetStyle().Alpha < 0.99f;
        WidgetSounds.Quiet();
        if (held)
            value = Math.Clamp((ImGui.GetIO().MousePos.X - left) / (right - left), 0f, 1f);
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            value = Math.Clamp(MathF.Round(value * 20f + MathF.Sign(wheel)) / 20f, 0f, 1f);
        if (MathF.Round(was * 20f) != MathF.Round(value * 20f))
            Sfx.Slider();
        var x = left + (right - left) * value;
        Bevel(draw, new float2(left, middle - 3f * k), new float2(right, middle + 3f * k), Well, true);
        if (value > 0f)
            draw.AddRectFilled(new float2(left, middle - 2f * k), new float2(x, middle + 2f * k), off ? TextFaint : Accent);
        Bevel(draw, new float2(x - 5f * k, middle - 9f * k), new float2(x + 5f * k, middle + 9f * k), held || hovered ? RaisedHover : Raised, false);
        Instruments.Figures(draw, 14f * k, new float2(at.X + width, Y + 6f * k), off ? TextFaint : Accent, show(value), Align.Right);
        Y += Pitch * k;
        return value;
    }

    /// A handle set in notches, lying along the page, its name over it: a cell for each, those below its place part lit and its place
    /// lit. Clicked or dragged over, it goes to the cell under the pointer; the wheel over it steps it. Its place, changed or not.
    public int Notches(string name, string id, int place, string[] names)
    {
        Instruments.Words(draw, 14f * k, new float2(at.X, Y), TextDim, name);
        Y += 20f * k;
        var (min, max, gap) = (new float2(at.X, Y), new float2(at.X + width, Y + Tall * k), 3f * k);
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton($"##{id}", max - min);
        ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
        WidgetSounds.Quiet();
        var (held, hovered, was, most) = (ImGui.IsItemActive(), ImGui.IsItemHovered(), place, names.Length - 1);
        var cell = (width + gap) / names.Length;
        var under = Math.Clamp((int)MathF.Floor((ImGui.GetIO().MousePos.X - min.X) / cell), 0, most);
        if (held)
            place = under;
        else if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            place = Math.Clamp(place + Math.Sign(wheel), 0, most);
        if (place != was)
            Sfx.Slider();
        for (var i = 0; i <= most; i++)
            Instruments.Notch(draw, names[i], i, place, hovered && i == under, new float2(min.X + i * cell, min.Y), new float2(min.X + (i + 1) * cell - gap, max.Y), k);
        Y += 36f * k;
        return place;
    }
}
