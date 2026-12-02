using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// One line of a menu. An item either does something (OnSelect), or holds a value changed with left and right
/// (Value + OnChange), shown beside it; Meter draws the value as a slider. A heading names the rows under it (not picked).
public sealed class MenuItem
{
    public required string Label { get; init; }
    public Action? OnSelect { get; init; }
    public Func<string>? Value { get; init; }
    public Action<int>? OnChange { get; init; }
    public Func<float>? Meter { get; init; }
    public Func<bool>? Enabled { get; init; }
    public bool Heading { get; init; }

    public bool IsEnabled => Enabled?.Invoke() ?? true;

    /// Whether it can be picked (not a heading, and in use).
    public bool Pickable => !Heading && IsEnabled;
}

/// A vertical menu, driven by keyboard (arrows, W/S, Enter, left/right for values) and mouse alike.
public sealed class Menu
{
    private int _selected;
    private int _dragging = -1;
    private float _scroll;
    private float? _grab;
    private bool _reveal = true;

    /// The widest a meter row's readout gets, so its arrow stays put as the value changes.
    private const string MeterWidest = "100.0%";

    public List<MenuItem> Items { get; } = [];

    public int Selected
    {
        get => _selected;
        set => _selected = Math.Clamp(value, 0, Math.Max(0, Items.Count - 1));
    }

    public MenuItem? Current => Items.Count > 0 ? Items[_selected] : null;

    public Menu Add(MenuItem item)
    {
        Items.Add(item);
        return this;
    }

    /// Off any item out of use it's left on.
    public void Open()
    {
        if (Items.Count > 0 && !Items[_selected].Pickable)
            Move(1, quiet: true);
    }

    private void Move(int direction, bool quiet = false)
    {
        if (Items.Count == 0)
            return;

        _reveal = true;
        for (var i = 0; i < Items.Count; i++)
        {
            _selected = (_selected + direction + Items.Count) % Items.Count;
            if (Items[_selected].Pickable)
                break;
        }

        if (!quiet)
            Sfx.Hover();
    }

    /// Reads the keys; call once a frame when this menu has them.
    public void Update()
    {
        if (Items.Count == 0)
            return;

        if (Keyboard.Pressed(ImGuiKey.UpArrow, true) || Keyboard.Pressed(ImGuiKey.W, true))
            Move(-1);

        if (Keyboard.Pressed(ImGuiKey.DownArrow, true) || Keyboard.Pressed(ImGuiKey.S, true))
            Move(1);

        var item = Items[_selected];

        if (item.OnChange is not null && item.IsEnabled)
        {
            if (Keyboard.Pressed(ImGuiKey.LeftArrow, true) || Keyboard.Pressed(ImGuiKey.A, true))
                Change(item, -1);

            if (Keyboard.Pressed(ImGuiKey.RightArrow, true) || Keyboard.Pressed(ImGuiKey.D, true))
                Change(item, 1);
        }

        if (Keyboard.Pressed(ImGuiKey.Enter) || Keyboard.Pressed(ImGuiKey.KeypadEnter) || Keyboard.Pressed(ImGuiKey.Space))
            Activate(item);
    }

    private static void Change(MenuItem item, int direction)
    {
        item.OnChange!(direction);
        if (item.Meter is not null)
            Sfx.Slider();
        else
            Sfx.Toggle();
    }

    /// Steps a meter's value toward a 0..1 target (a click or drag on its bar), stopping at the closest step.
    private static bool SeekMeter(MenuItem item, float target)
    {
        var changed = false;
        for (var n = 0; n < 200; n++)
        {
            var current = item.Meter!();
            var direction = target > current ? 1 : -1;
            item.OnChange!(direction);
            var next = item.Meter!();

            if (MathF.Abs(next - target) >= MathF.Abs(current - target))
            {
                if (next != current)
                    item.OnChange!(-direction);
                break;
            }

            changed = true;
        }

        return changed;
    }

    private static void Activate(MenuItem item)
    {
        if (!item.Pickable)
            return;

        if (item.OnSelect is not null)
        {
            Sfx.Select();
            item.OnSelect();
        }
        else if (item.OnChange is not null)
        {
            Change(item, 1);
        }
    }

    private static float ItemHeight => S(42f);
    private static float HeadingHeight => S(58f);
    private static float HeadingSize => S(25f);

    /// A heading's colour: a light grey.
    private static readonly Rgba HeadingColour = Rgba.Hex(0xB4B4B4);

    private static float Height(MenuItem item) => item.Heading ? HeadingHeight : ItemHeight;

    private float RowTop(float listTop, int index)
    {
        var y = listTop;
        for (var i = 0; i < index; i++)
            y += Height(Items[i]);
        return y;
    }

    private static bool MouseMoved
    {
        get
        {
            var d = ImGui.GetIO().MouseDelta;
            return d.X * d.X + d.Y * d.Y > 0.5f;
        }
    }

    /// In a panel from min to max, a label on the left of each row and its value on the right, between its arrows (a slider's
    /// number before its track, its handle dragged along it); headings over their rows; scrolled past its height; the row picked on the
    /// accent bar (Frame.Lit).
    public void Draw(ImDrawListPtr draw, float2 min, float2 max)
    {
        var mouse = ImGui.GetIO().MousePos;
        var clicked = Keyboard.Clicked();
        Frame.Panel(draw, min, max);
        var left = min.X + S(12f);
        var width = max.X - S(12f) - left;
        var viewTop = min.Y + S(12f);
        var viewBottom = max.Y - S(12f);
        var view = viewBottom - viewTop;
        var total = RowTop(0f, Items.Count);
        var overflow = MathF.Max(0f, total - view);
        if (overflow > 0f)
            width -= S(16f);
        var overList = Frame.Over(new float2(left, viewTop), new float2(max.X, viewBottom));
        if (overList)
            _scroll -= ImGui.GetIO().MouseWheel * ItemHeight * 2f;
        if (_reveal && Items.Count > 0)
        {
            // (A row first under its heading brings the heading into view with it.)
            var rowTop = RowTop(0f, _selected);
            var from = _selected > 0 && Items[_selected - 1].Heading ? RowTop(0f, _selected - 1) : rowTop;
            _scroll = Math.Clamp(_scroll, rowTop + ItemHeight - view, from);
            _reveal = false;
        }

        _scroll = Math.Clamp(_scroll, 0f, overflow);
        draw.PushClipRect(new float2(left, viewTop), new float2(left + width, viewBottom), true);

        var y = viewTop - _scroll;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var height = Height(item);
            if (item.Heading)
            {
                var size = Frame.CapsSize(HeadingSize, item.Label);
                Frame.Caps(draw, HeadingSize, new float2(left + S(14f), y + height - size.Y - S(10f)), HeadingColour, item.Label);
                y += height;
                continue;
            }

            var enabled = item.IsEnabled;
            var selected = i == _selected;
            var rowMin = new float2(left, y);
            var rowMax = new float2(left + width, y + height);
            var mid = y + height * 0.5f;

            // The value's layout first, so clicks can be aimed at its parts: [<] readout [>], or a slider's readout [track].
            var right = rowMax.X - S(14f);
            var valueSize = Frame.TextSize;
            var changeable = item.OnChange is not null && enabled;
            var slider = item.Meter is not null;
            var value = item.Value?.Invoke() ?? "";
            var valueRight = changeable && !slider ? right - S(18f) : right - S(8f);
            var barWidth = S(220f);
            var barMin = new float2(valueRight - barWidth, mid - S(5f));
            var readoutRight = slider ? barMin.X - S(22f) : valueRight;
            var readoutWidth = Frame.CapsSize(valueSize, item.Meter is not null && MeterWidest.Length > value.Length ? MeterWidest : value).X;
            var leftArrowX = readoutRight - readoutWidth - S(14f);
            var rightArrowX = right - S(4f);
            var hit = S(14f);

            var hovered = enabled && overList && mouse.X >= rowMin.X && mouse.X <= rowMax.X && mouse.Y >= rowMin.Y && mouse.Y < rowMax.Y;
            var onLeftArrow = hovered && changeable && !slider && MathF.Abs(mouse.X - leftArrowX) <= hit;
            var onRightArrow = hovered && changeable && !slider && mouse.X >= rightArrowX - hit;
            var onBar = hovered && changeable && slider && mouse.X >= barMin.X - S(10f) && mouse.X <= barMin.X + barWidth + S(10f);
            var onValue = hovered && changeable && !slider && mouse.X > leftArrowX + hit && mouse.X < rightArrowX - hit;

            if (hovered)
            {
                if (_selected != i && MouseMoved)
                {
                    _selected = i;
                    Sfx.Hover();
                }

                // Arrows step, and keep stepping while held; the readout steps forward; the bar seeks.
                var repeat = ImGui.IsMouseClicked(ImGuiMouseButton.Left, true);
                if (onLeftArrow && repeat)
                {
                    _selected = i;
                    Change(item, -1);
                }
                else if (onRightArrow && repeat)
                {
                    _selected = i;
                    Change(item, 1);
                }
                else if (onBar && clicked)
                {
                    _selected = i;
                    _dragging = i;
                }
                else if (onValue && clicked)
                {
                    _selected = i;
                    Change(item, 1);
                }
                else if (clicked)
                {
                    _selected = i;
                    if (item.OnSelect is not null)
                        Activate(item);
                }

                if (item.OnSelect is not null || onLeftArrow || onRightArrow || onBar || onValue)
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }

            if (_dragging == i)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left) && item.Meter is not null)
                {
                    if (SeekMeter(item, Math.Clamp((mouse.X - barMin.X) / barWidth, 0f, 1f)))
                        Sfx.Slider();
                }
                else
                {
                    _dragging = -1;
                }
            }

            // (The one picked on the accent bar, the one under the pointer washed a little.)
            if (selected)
                Frame.Lit(draw, rowMin, rowMax);
            else if (hovered)
                Frame.Hovered(draw, rowMin, rowMax);

            var labelColor = !enabled ? TextFaint : selected ? Rgba.White : Frame.Words;
            var labelHeight = Frame.CapsSize(Frame.TextSize, item.Label).Y;
            Frame.Caps(draw, Frame.TextSize, new float2(left + S(14f), mid - labelHeight * 0.5f), labelColor, item.Label);

            var arrowColor = selected ? Rgba.White : Frame.Dim;
            if (item.Value is not null)
            {
                if (slider)
                    Slider(draw, new float2(barMin.X, mid), barWidth, item.Meter!(), enabled, selected || _dragging == i);
                var valueHeight = Frame.CapsSize(valueSize, value).Y;
                Frame.Caps(draw, valueSize, new float2(readoutRight, mid - valueHeight * 0.5f), !enabled ? TextFaint : selected ? Rgba.White : Frame.Words, value, Align.Right);

                if (changeable && !slider)
                {
                    Canvas.Arrow(draw, new float2(leftArrowX, mid), S(9f), onLeftArrow ? Style.Text : arrowColor, true);
                    Canvas.Arrow(draw, new float2(rightArrowX, mid), S(9f), onRightArrow ? Style.Text : arrowColor);
                }
            }
            else if (item.OnSelect is not null)
            {
                Canvas.Arrow(draw, new float2(rightArrowX, mid), S(9f), arrowColor);
            }

            y += height;
        }

        draw.PopClipRect();

        Frame.ScrollBar(draw, new float2(max.X - S(14f), viewTop), new float2(max.X - S(8f), viewBottom), ref _scroll, total, view, ref _grab);
    }

    /// A slider along a line from its left end so wide: a thin track, the part up to its value in the accent, a square handle at it
    /// (white while it's picked or held); faint out of use.
    private static void Slider(ImDrawListPtr draw, float2 at, float width, float value, bool enabled, bool picked)
    {
        var x = at.X + width * Math.Clamp(value, 0f, 1f);
        var (line, knob) = (S(2f), S(7f));
        draw.AddRectFilled(new float2(at.X, at.Y - line * 0.5f), new float2(at.X + width, at.Y + line * 0.5f), Rgba.White.WithAlpha(enabled ? 0.18f : 0.08f));
        draw.AddRectFilled(new float2(at.X, at.Y - line * 0.5f), new float2(x, at.Y + line * 0.5f), enabled ? Frame.Bar : TextFaint);
        draw.AddRectFilled(new float2(x - knob, at.Y - knob), new float2(x + knob, at.Y + knob), !enabled ? TextFaint : picked ? Rgba.White : Frame.Words);
    }
}
