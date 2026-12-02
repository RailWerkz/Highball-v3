using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace RailWerkz.UI;

/// One line of a menu. An item either does something (OnSelect), or holds a value changed with left and right
/// (Value + OnChange), shown beside it; Meter draws the value as a bar.
public sealed class MenuItem
{
    public required string Label { get; init; }
    public Action? OnSelect { get; init; }
    public Func<string>? Value { get; init; }
    public Action<int>? OnChange { get; init; }
    public Func<float>? Meter { get; init; }
    public Func<bool>? Enabled { get; init; }
    public bool SeparatorAfter { get; init; }

    /// Changing the value plays no tick (the change makes its own sound).
    public bool Silent { get; init; }

    public bool IsEnabled => Enabled?.Invoke() ?? true;
}

public enum MenuLook
{
    /// A column of buttons (Frame.Button), the one picked lit: the front page.
    Buttons,
    /// Settings: a list in a panel, a label on the left of each row and its value on the right, between its arrows; the row picked lit.
    Rows,
}

/// A vertical menu, driven by keyboard (arrows, W/S, Enter, left/right for values) and mouse alike.
public sealed class Menu
{
    private int _selected;
    private int _dragging = -1;
    private float _scroll;
    private bool _reveal = true;

    /// The widest a meter row's readout gets, so its arrow stays put as the value changes.
    private const string MeterWidest = "100.0%";

    public List<MenuItem> Items { get; } = [];
    public MenuLook Look { get; set; } = MenuLook.Buttons;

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
        if (Items.Count > 0 && !Items[_selected].IsEnabled)
            Move(1);
    }

    private void Move(int direction)
    {
        if (Items.Count == 0)
            return;

        _reveal = true;
        for (var i = 0; i < Items.Count; i++)
        {
            _selected = (_selected + direction + Items.Count) % Items.Count;
            if (Items[_selected].IsEnabled)
                break;
        }

        Sfx.Hover();
    }

    /// Reads the keys; call once a frame when this menu has them.
    public void Update(bool focused = true)
    {
        if (!focused || Items.Count == 0)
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
        if (!item.Silent)
            Sfx.Hover();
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
        if (!item.IsEnabled)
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

    private float ItemHeight => Look == MenuLook.Buttons ? S(50f) : S(42f);
    private float Gap => Look == MenuLook.Buttons ? S(12f) : 0f;
    private float SeparatorGap => Look == MenuLook.Buttons ? S(26f) : S(18f);

    private float RowTop(float listTop, int index)
    {
        var y = listTop;
        for (var i = 0; i < index; i++)
            y += ItemHeight + Gap + (Items[i].SeparatorAfter ? SeparatorGap : 0f);
        return y;
    }

    /// How tall it is, all its items shown.
    public float Height => Items.Count == 0 ? 0f : RowTop(0f, Items.Count) - Gap;

    private static bool MouseMoved
    {
        get
        {
            var d = ImGui.GetIO().MouseDelta;
            return d.X * d.X + d.Y * d.Y > 0.5f;
        }
    }

    /// Buttons: stacked down from min, as wide as min to max. Rows: in a box from min to max, scrolled past its height.
    public void Draw(ImDrawListPtr draw, float2 min, float2 max, bool focused = true)
    {
        if (Look == MenuLook.Buttons)
            DrawButtons(draw, min, max, focused);
        else
            DrawRows(draw, min, max, focused);
    }

    private void DrawButtons(ImDrawListPtr draw, float2 min, float2 max, bool focused)
    {
        var y = min.Y;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var rowMin = new float2(min.X, y);
            var rowMax = new float2(max.X, y + ItemHeight);
            if (focused && item.IsEnabled && Frame.Over(rowMin, rowMax) && _selected != i && MouseMoved)
            {
                _selected = i;
                Sfx.Hover();
            }

            if (Frame.Button(draw, rowMin, rowMax, item.Label, lit: focused && i == _selected, enabled: item.IsEnabled) && focused)
            {
                _selected = i;
                item.OnSelect?.Invoke();
            }

            y += ItemHeight + Gap;
            if (item.SeparatorAfter)
                y += SeparatorGap;
        }
    }

    private void DrawRows(ImDrawListPtr draw, float2 min, float2 max, bool focused)
    {
        var mouse = ImGui.GetIO().MousePos;
        var clicked = focused && Keyboard.Clicked();
        var height = ItemHeight;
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
        if (overList && focused)
            _scroll -= ImGui.GetIO().MouseWheel * height * 2f;
        if (_reveal && Items.Count > 0)
        {
            var rowTop = RowTop(0f, _selected);
            _scroll = Math.Clamp(_scroll, rowTop + height - view, rowTop);
            _reveal = false;
        }

        _scroll = Math.Clamp(_scroll, 0f, overflow);
        draw.PushClipRect(new float2(left, viewTop), new float2(left + width, viewBottom), true);

        var y = viewTop - _scroll;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var enabled = item.IsEnabled;
            var selected = focused && i == _selected;
            var rowMin = new float2(left, y);
            var rowMax = new float2(left + width, y + height);
            var mid = y + height * 0.5f;

            // The value's layout first, so clicks can be aimed at its parts: [<] readout [bar] [>].
            var right = rowMax.X - S(14f);
            var valueSize = Frame.TextSize;
            var changeable = item.OnChange is not null && enabled;
            var value = item.Value?.Invoke() ?? "";
            var valueRight = changeable ? right - S(18f) : right;
            var barWidth = S(160f);
            var barMin = new float2(valueRight - barWidth, mid - S(5f));
            var readoutRight = item.Meter is not null ? barMin.X - S(14f) : valueRight;
            var readoutWidth = Canvas.TextSize(Regular, valueSize, item.Meter is not null && MeterWidest.Length > value.Length ? MeterWidest : value).X;
            var leftArrowX = readoutRight - readoutWidth - S(14f);
            var rightArrowX = right - S(4f);
            var hit = S(14f);

            var hovered = focused && enabled && overList && mouse.X >= rowMin.X && mouse.X <= rowMax.X && mouse.Y >= rowMin.Y && mouse.Y < rowMax.Y;
            var onLeftArrow = hovered && changeable && MathF.Abs(mouse.X - leftArrowX) <= hit;
            var onRightArrow = hovered && changeable && mouse.X >= rightArrowX - hit;
            var onBar = hovered && changeable && item.Meter is not null && mouse.X >= barMin.X && mouse.X <= barMin.X + barWidth;
            var onValue = hovered && changeable && item.Meter is null && mouse.X > leftArrowX + hit && mouse.X < rightArrowX - hit;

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
                    if (SeekMeter(item, Math.Clamp((mouse.X - barMin.X) / barWidth, 0f, 1f)) && !item.Silent)
                        Sfx.Hover();
                }
                else
                {
                    _dragging = -1;
                }
            }

            // (The row plain on black; the one picked lit across, the one under the pointer a little.)
            if (selected || hovered)
                draw.AddRectFilled(rowMin, rowMax, selected ? Frame.Pick : Rgba.Hex(0x23252A), S(3f));

            var labelColor = !enabled ? TextFaint : Style.Text;
            var labelHeight = Canvas.TextSize(Regular, Frame.TextSize, item.Label).Y;
            Canvas.Text(draw, Regular, Frame.TextSize, new float2(left + S(14f), mid - labelHeight * 0.5f), labelColor, item.Label);

            var arrowColor = selected ? Style.Text : TextDim;
            if (item.Value is not null)
            {
                if (item.Meter is not null)
                    Canvas.SegmentBar(draw, barMin, barMin + new float2(barWidth, S(10f)), item.Meter(), selected ? Style.Text : Frame.Pick, 16);
                var valueHeight = Canvas.TextSize(Regular, valueSize, value).Y;
                Canvas.Text(draw, Regular, valueSize, new float2(readoutRight, mid - valueHeight * 0.5f), enabled ? Style.Text : TextFaint, value, Align.Right);

                if (changeable)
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

            // (A group's end: a gap with the box's line across it.)
            if (item.SeparatorAfter)
            {
                draw.AddLine(new float2(left, y + SeparatorGap * 0.5f), new float2(left + width, y + SeparatorGap * 0.5f), Frame.PanelLine.Fade(0.5f), 1f);
                y += SeparatorGap;
            }
        }

        draw.PopClipRect();

        if (overflow > 0f)
        {
            var thumb = MathF.Max(S(24f), view * view / total);
            var at = viewTop + (view - thumb) * (_scroll / overflow);
            var x = max.X - S(14f);
            draw.AddRect(new float2(x, viewTop), new float2(x + S(8f), viewBottom), Frame.PanelLine, S(4f), ImDrawFlags.None, 1f);
            draw.AddRectFilled(new float2(x + 1f, at + 1f), new float2(x + S(8f) - 1f, at + thumb - 1f), Rgba.Hex(0x6A6F77), S(3f));
        }
    }
}
