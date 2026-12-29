using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V4's panels round the view: the Hierarchy down the left, the Properties of what's selected down the right (the old editor's
/// Inspector, Object and Operations tabs in one), and along the bottom the problems and the console, with the pictures or the table of
/// the tool that's on beside them. Each as wide or as tall as it's dragged, and put away from Window.
public sealed partial class EditorScreen
{
    private static float PanelPad => S(14f);

    /// A panel's heading; how far down what's under it starts.
    private static float PanelHeading(float2 min, string name)
    {
        var font = HeadSize(17f);
        var height = Canvas.TextSize(PlateFont, font, name).Y;
        Canvas.Text(ImGui.GetWindowDrawList(), PlateFont, font, new float2(min.X + PanelPad, MathF.Round(min.Y + (S(32f) - height) * 0.5f)), Text, name);
        return min.Y + S(32f);
    }

    /// A panel's edge, dragged to make it bigger or smaller: which way it runs, and what a drag to a place makes it.
    private static void Grip(string id, float2 min, float2 max, Action<float2> drag)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton(id, max - min);
        if (!ImGui.IsItemHovered() && !ImGui.IsItemActive())
            return;
        var across = max.X - min.X < max.Y - min.Y;
        ImGui.SetMouseCursor(across ? ImGuiMouseCursor.ResizeEW : ImGuiMouseCursor.ResizeNS);
        ImGui.GetWindowDrawList().AddRectFilled(min, max, (Flat ? TextDim : Accent).WithAlpha(0.6f));
        if (ImGui.IsItemActive())
            drag(ImGui.GetIO().MousePos);
    }

    // --- The Hierarchy. ---

    /// The regions shut, and the kinds in them open (each its region and which).
    private readonly HashSet<string> _regionsShut = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string, int)> _kindsOpen = [];

    private void DrawHierarchy()
    {
        if (!_showOutliner)
            return;
        var (min, max) = _leftBox;
        BeginDock("##v4hierarchy", min, max, Surface, default);
        var top = PanelHeading(min, "Hierarchy");
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), (S(27f) - ImGui.GetFontSize()) * 0.5f));
        ImGui.SetCursorScreenPos(new float2(min.X + PanelPad, top));
        FindBox("##v4hierarchyfind", _outlineSearch, "Find", max.X - min.X - PanelPad * 2f);
        ImGui.PopStyleVar();
        UpdateOutline();

        top += S(27f) + S(8f);
        ImGui.SetCursorScreenPos(new float2(min.X + 1f, top));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        if (ImGui.BeginChild("##v4hierarchyrows", new float2(max.X - min.X - S(5f), max.Y - top - 1f)))
            HierarchyRows();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        Grip("##v4hierarchygrip", new float2(max.X - S(4f), min.Y), max, to => _leftWidth = Math.Clamp(to.X / S(1f), 180f, 700f));
        ImGui.End();
    }

    /// A box to type what's looked for in, its name on it while it's empty.
    private static void FindBox(string id, ImInputString typed, string name, float width)
    {
        var at = ImGui.GetCursorScreenPos();
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.SetNextItemWidth(width);
        ImGui.InputText(id, typed, ImGuiInputTextFlags.AutoSelectAll, null, IntPtr.Zero);
        ImGui.PopStyleVar();
        var list = ImGui.GetWindowDrawList();
        if (!ImGui.IsItemActive() && typed.ToString().Length == 0)
            list.AddText(at + ImGui.GetStyle().FramePadding, TextDim, name);
        Bevel(list, at, ImGui.GetItemRectMax(), null, true);
    }

    /// Each region (only where there's more than one), its kinds with how many of each, and in one that's open, each thing: a click selects
    /// it, two take the view to it. A search opens every kind with something in it. Only the rows in sight are drawn.
    private void HierarchyRows()
    {
        var search = _outlineSearch.ToString().Trim();
        var (left, right) = (ImGui.GetCursorScreenPos().X, ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X);
        var (from, to) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowSize().Y);
        var (y, height) = (ImGui.GetCursorScreenPos().Y, S(28f));
        var start = y;
        var regions = _outline.Count > 1;
        OutlineItem? chosen = null;
        var go = false;
        foreach (var (region, groups) in _outline)
        {
            var found = search.Length == 0 ? groups : [.. groups.Select(g => g.FindAll(i => Matches(i, search)))];
            if (found.All(g => g.Count == 0))
                continue;
            if (regions)
            {
                var open = search.Length > 0 || !_regionsShut.Contains(region);
                if (Row($"##region{region}", region, 0f, open, null, false) && !_regionsShut.Remove(region))
                    _regionsShut.Add(region);
                if (!open)
                    continue;
            }

            var inset = regions ? S(14f) : 0f;
            for (var g = 0; g < found.Length; g++)
            {
                if (found[g].Count == 0)
                    continue;
                var open = search.Length > 0 || _kindsOpen.Contains((region, g));
                if (Row($"##kind{g}{region}", OutlineGroups[g], inset, open, found[g].Count, false) && !_kindsOpen.Remove((region, g)))
                    _kindsOpen.Add((region, g));
                if (!open)
                    continue;
                var items = found[g];
                var first = Math.Clamp((int)((from - y) / height), 0, items.Count);
                var last = Math.Clamp((int)((to - y) / height) + 1, first, items.Count);
                var foot = y + items.Count * height;
                y += first * height;
                for (var k = first; k < last; k++)
                {
                    var item = items[k];
                    if (Row($"##item{g}.{k}{region}", item.Label, inset, null, null, OutlineSelected(item)))
                        chosen = item;
                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        (chosen, go) = (item, true);
                    if (ImGui.BeginPopupContextItem())
                    {
                        if (ImGui.MenuItem("Select and go to"))
                            (chosen, go) = (item, true);
                        ImGui.EndPopup();
                    }
                }

                y = foot;
            }
        }

        ImGui.SetCursorScreenPos(new float2(left, start));
        ImGui.Dummy(new float2(1f, MathF.Max(y - start, 1f)));
        if (chosen is not null)
            Choose(chosen, go);

        // (A row: an arrow where it opens, its name, how many are in it; the selected one the accent right across.)
        bool Row(string id, string name, float inset, bool? open, int? count, bool selected)
        {
            var (at, top) = (new float2(left, y), y);
            y += height;
            if (y < from || top > to)
                return false;
            ImGui.SetCursorScreenPos(at);
            var clicked = ImGui.InvisibleButton(id, new float2(right - left, height));
            var list = ImGui.GetWindowDrawList();
            var foot = new float2(right, y);
            if (selected)
                list.AddRectFilled(at, foot, Accent);
            else if (ImGui.IsItemHovered())
                list.AddRectFilled(at, foot, RaisedHover.Fade(0.6f));
            var colour = selected ? OnAccent : Text;
            var (x, middle, r) = (left + S(13f) + inset, top + height * 0.5f, S(3f));
            if (open is { } down)
                list.AddTriangleFilled(new float2(x, middle - r), down ? new float2(x + r * 2f, middle - r) : new float2(x + r * 1.6f, middle),
                    down ? new float2(x + r, middle + r * 0.6f) : new float2(x, middle + r), TextDim);
            var room = right - S(10f);
            if (count is { } many)
            {
                var figure = many.ToString("N0", CultureInfo.InvariantCulture);
                var size = Canvas.TextSize(Mono, S(12.5f), figure);
                room -= size.X;
                Canvas.Text(list, Mono, S(12.5f), new float2(room, MathF.Round(middle - size.Y * 0.5f)), Accent, figure);
                room -= S(8f);
            }

            list.PushClipRect(at, new float2(room, y), true);
            Canvas.Text(list, Regular, S(13f), new float2(x + S(15f), MathF.Round(middle - Canvas.TextSize(Regular, S(13f), name).Y * 0.5f)), colour, name);
            list.PopClipRect();
            return clicked;
        }
    }

    // --- The Properties. ---

    /// Whether anything's in them: something's selected, or a part of a bridge or tunnel is picked.
    private bool SelectionShown => Selected.Kind != SelKind.None && Holds(Selected.Kind) ||
                                   _tool == Tool.Structures && (_bridgePicked is not null || _roadBridgePicked is not null || _spanPicked is not null || _tunnelPicked is not null || _wallPicked is not null) ||
                                   _tool == Tool.Fence && _fencePicked is not null;

    /// Drawn once, by the next Title: what goes under it (the selection's actions).
    private static Action? _underTitle;

    private void DrawProperties()
    {
        if (_focusInspector)
            (_focusInspector, _showInspector) = (false, true);
        if (!_showInspector)
            return;
        var (min, max) = _rightBox;
        BeginDock("##v4properties", min, max, Surface, default);
        var top = PanelHeading(min, "Properties");
        var shut = false;
        if (SelectionShown)
        {
            var button = new float2(S(24f), S(24f));
            var at = new float2(max.X - PanelPad - button.X, min.Y + S(4f));
            var selected = Selected.Kind != SelKind.None;
            shut = PictureButton("##v4unselect", "close", at, button, "Clear the selection (Esc)");
            at.X -= button.X + S(2f);
            if (PictureButton("##v4selectionmenu", "more", at, button, Keyed("What else can be done to it", "Editor.SelectionMenu"), selected))
                _openSelectionMenu = true;
            at.X -= button.X + S(2f);
            if (PictureButton("##v4focus", "focus", at, button, Keyed("Fly to it", "Editor.Focus"), selected))
                FocusSelection();

            ImGui.SetCursorScreenPos(new float2(min.X + S(5f), top));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.Float4);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(PanelPad - S(5f), S(2f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, S(9f));
            // (Its own scroll for each kind, so one long one doesn't leave the next scrolled past its top.)
            ImGui.BeginChild($"##v4propertiesof{Selected.Kind}", new float2(max.X - min.X - S(6f), max.Y - top - 1f), ImGuiChildFlags.AlwaysUseWindowPadding);
            ImGui.PopStyleVar(2);
            _underTitle = SelectionActions;
            DrawInspector();
            _underTitle = null;
            if (selected && Selected.Kind == SelKind.Object)
                DrawObjectTab();
            if (selected && (Selected.Kind == SelKind.Junction || SelectedLine().Length > 0))
            {
                // (Shut to begin with: a whole line's signals are worked out while it's open.)
                ImGui.Dummy(new float2(0f, S(6f)));
                if (Fold("Signalling", ImGui.GetContentRegionAvail().X))
                    DrawOperationsTab();
            }

            ImGui.Dummy(new float2(0f, S(8f)));
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        Grip("##v4propertiesgrip", min, new float2(min.X + S(4f), max.Y), to => _rightWidth = Math.Clamp((max.X - to.X) / S(1f), 240f, 700f));
        ImGui.End();
        if (!shut)
            return;
        ClearSelection();
        (_bridgePicked, _roadBridgePicked, _spanPicked) = (null, null, null);
        ClearWall();
        ClearOutline();
        ClearTunnel();
        _fencePicked = null;
    }

    private static readonly HashSet<string> _unfolded = [];

    /// A part of the Properties put away under its name till it's clicked; whether it's open.
    private static bool Fold(string name, float width)
    {
        var (at, height) = (ImGui.GetCursorScreenPos(), S(28f));
        if (ImGui.InvisibleButton($"##fold{name}", new float2(width, height)) && !_unfolded.Remove(name))
            _unfolded.Add(name);
        var open = _unfolded.Contains(name);
        var list = ImGui.GetWindowDrawList();
        Bevel(list, at, at + new float2(width, height), ImGui.IsItemHovered() ? RaisedHover : Raised, ImGui.IsItemActive());
        var (middle, r) = (at + new float2(S(15f), height * 0.5f), S(3f));
        list.AddTriangleFilled(middle + new float2(-r, -r), middle + (open ? new float2(r, -r) : new float2(r * 0.6f, 0f)), middle + (open ? new float2(0f, r * 0.6f) : new float2(-r, r)), TextDim);
        list.AddText(new float2(at.X + S(28f), at.Y + (height - ImGui.GetTextLineHeight()) * 0.5f), Text, name);
        return open;
    }

    /// A button after others on a row, so far on from the last; in EDITOR_V4, on a row of its own where it wouldn't fit.
    private static void SameRow(string label, float gap)
    {
        ImGui.SameLine(0f, gap);
        var name = label.Split("##")[0];
        if (!LegacyEditor && ImGui.GetContentRegionAvail().X < (Flat ? ActionWidth(name) : ImGui.CalcTextSize(name).X) + ImGui.GetStyle().FramePadding.X * 2f)
            ImGui.NewLine();
    }

    /// What's done to the track or the node selected, a key each, as many to a row as fit: under its name.
    private void SelectionActions()
    {
        var actions = ActionsOfSelection();
        if (actions.Count == 0)
            return;
        if (_form)
        {
            FormActions(actions);
            return;
        }

        var from = ImGui.GetCursorScreenPos();
        var (right, gap) = (from.X + ImGui.GetContentRegionAvail().X, S(4f));
        var at = from;
        Action? taken = null;
        foreach (var (name, enabled, act, tip) in actions)
        {
            var width = KeyWidth(name);
            if (at.X > from.X && at.X + width > right)
                at = new float2(from.X, at.Y + ControlHeight + gap);
            if (KeyAt($"##v4do{name}", name, at, new float2(width, ControlHeight), false, enabled, tip))
                taken = act;
            at.X += width + gap;
        }

        ImGui.SetCursorScreenPos(from);
        ImGui.Dummy(new float2(0f, at.Y + ControlHeight - from.Y));
        // (Done once the keys are all drawn: it changes what's selected.)
        taken?.Invoke();
    }

    private List<(string Name, bool Enabled, Action Do, string Tip)> ActionsOfSelection()
    {
        var actions = new List<(string Name, bool Enabled, Action Do, string Tip)>();
        if (Selected.Kind == SelKind.Run && _selectedRun is { Count: > 0 } run)
        {
            var shapeable = ShapeRefused(run) is null;
            var spirals = SpiralsFor(run);
            actions.Add(("Reverse", shapeable, () => ReverseRun(run), "Reverse its direction"));
            actions.Add(("Straighten", shapeable, () => StraightenRun(run), "One straight between its ends"));
            actions.Add(("Smooth", shapeable, () => SmoothRun(run), "Smooth its curves"));
            actions.Add(("Add spirals", spirals is not null, () => AddSpirals(run, spirals!.Value), "Ease it into and out of its curves"));
        }
        else if (Selected.Kind == SelKind.Node && _selected is { } node)
        {
            actions.Add(("Raise", true, () => NudgeSelectedNode(1), Keyed("Raise the node", "Node.Raise")));
            actions.Add(("Lower", true, () => NudgeSelectedNode(-1), Keyed("Lower the node", "Node.Lower")));
            actions.Add(("Release height", node.Held, () => NudgeSelectedNode(0), Keyed("Let the node's height be worked out again", "Node.Release")));
        }

        return actions;
    }

    /// A row of the Properties: its name dim on the left, and where its control goes and how wide it is.
    private static (float2 At, float Width) PropertyRow(string name, float width)
    {
        var at = ImGui.GetCursorScreenPos();
        at = new float2(MathF.Round(at.X), MathF.Round(at.Y));
        ImGui.Dummy(new float2(width, ControlHeight));
        LineWords(_form ? at - new float2(FormMargin, 0f) : at, name, TextDim);
        // (EDITOR_V5: its name in the margin, its control where they all are.)
        var label = _form ? 0f : S(66f);
        return (new float2(MathF.Round(at.X + label), at.Y), MathF.Floor(width - label));
    }

    /// A choice of a few across a row of the Properties, each key as wide as the next.
    private void PropertyChoice<T>(string name, string id, IReadOnlyList<(T Value, string Name)> options, T? now, Action<T> pick, float width, Func<T, bool>? enabled = null)
    {
        var after = ImGui.GetCursorScreenPos();
        var (at, room) = PropertyRow(name, width);
        after.Y = ImGui.GetCursorScreenPos().Y;
        var each = MathF.Floor((room - KeyGap * (options.Count - 1)) / options.Count);
        for (var k = 0; k < options.Count; k++)
        {
            var on = now is not null && EqualityComparer<T>.Default.Equals(options[k].Value, now);
            var wide = k == options.Count - 1 ? room - (each + KeyGap) * k : each;
            if (KeyAt($"##{id}{k}", options[k].Name, at + new float2((each + KeyGap) * k, 0f), new float2(wide, ControlHeight), on, enabled?.Invoke(options[k].Value) ?? true) && !on)
                pick(options[k].Value);
        }

        // (On to the next row, with no more room than the row itself left.)
        ImGui.SetCursorScreenPos(new float2(after.X, after.Y - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.Dummy(new float2(0f, 0f));
    }

    /// The signal selected: what it's showing, drawn, then each thing about it a row.
    private void SignalProperties(TrackSignal signal, float width, Action<TrackSignal> change)
    {
        if (_form)
        {
            _formName = $"Signal {signal.Id}";
            Unindented(room => SignalCard(signal, room));
        }
        else
            SignalCard(signal, width);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, S(Flat ? 4f : 7f)));
        ImGui.Dummy(new float2(0f, S(1f)));
        PropertyChoice("Kind", "kind", [(SignalKind.Automatic, "Automatic"), (SignalKind.Controlled, "Controlled")], signal.Kind, kind => change(signal with { Kind = kind }), width);

        // (A dwarf's one head, and a colour position light's; a mast's, as many as it's given, or as its routes need.)
        if (!signal.Dwarf && !signal.Heads.Contains(SignalType.ColorPositionLight))
            PropertyChoice("Heads", "heads", [(0, "Auto"), (1, "1"), (2, "2"), (3, "3")], signal.HeadsSet ? signal.Heads.Length : 0,
                n => change(n == 0 ? signal with { HeadsSet = false }
                    : signal with { HeadsSet = true, Heads = [.. Enumerable.Range(0, n).Select(k => k < signal.Heads.Length ? signal.Heads[k] : signal.Heads[^1])] }), width);
        for (var h = 0; h < signal.Heads.Length; h++)
        {
            var (head, type) = (h, signal.Heads[h]);
            void Styled(SignalType to)
            {
                var heads = signal.Heads.ToArray();
                heads[head] = to;
                change(signal with { HeadsSet = true, Heads = TrackSignal.IsDwarf(to) || signal.Dwarf ? [to] : TrackSignal.MastOf(heads) });
            }

            var light = type is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour;
            var (at, room) = PropertyRow(signal.Heads.Length == 1 ? "Head" : h == 0 ? "Top" : h == signal.Heads.Length - 1 ? "Bottom" : "Middle", width);
            var after = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(at);
            ListBox($"##inspecthead{h}", SignalTypes, TrackSignal.IsDwarf(type) ? SignalType.Dwarf : light ? SignalType.ColorLight : type, Styled, room);
            ImGui.SetCursorScreenPos(after);
            if (light)
                PropertyChoice("Lights", $"lights{h}", LightCounts, type, Styled, width);
            else if (TrackSignal.IsDwarf(type))
            {
                (at, room) = PropertyRow("Lights", width);
                after = ImGui.GetCursorScreenPos();
                ImGui.SetCursorScreenPos(at);
                ListBox($"##inspectdwarf{h}", DwarfKinds, type, Styled, room);
                ImGui.SetCursorScreenPos(after);
            }
        }

        // (On its own mast, or the bridge over its joint, if there's one.)
        var over = _world.Track.Nodes.TryGetValue(signal.Joint, out var joint) ? BridgeOver((joint.X, joint.Z)) : null;
        PropertyChoice("Mount", "mount", [(false, "Mast"), (true, "Bridge")], signal.Bridge != 0, on => change(signal with { Bridge = on ? over!.Id : 0 }), width, on => !on || over is not null);
        PropertyChoice("Side", "side", [(Hand.Left, "Left"), (Hand.Right, "Right")], signal.Side, side => change(signal with { Side = side }), width);
        PropertyChoice("Aspects", "aspects", [(3, "3-aspect"), (4, "4-aspect")], signal.Aspects, aspects => change(signal with { Aspects = aspects }), width);
        if (!signal.Dwarf)
        {
            var antenna = signal.HasAntenna;
            if (!_form)
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + S(66f));
            if (ImGui.Checkbox("Radio antenna##inspectantenna", ref antenna))
                change(signal with { Antenna = antenna });
        }

        // (Turned round: governing the other way across its joint, if track leaves that way.)
        var behind = joint?.Segments.Where(s => s != _world.Track.FacingSegment(signal))
            .MaxBy(s => Leaving(s, joint) is var d ? -(d.X * WayOf(signal.Facing).X + d.Z * WayOf(signal.Facing).Z) : 0.0);
        ImGui.BeginDisabled(behind is null);
        if (Press("Turn round##turnsignal", new float2(width, ControlHeight)) && behind is not null && joint is not null)
            change(signal with { Facing = BearingOf(Leaving(behind, joint)) });
        ImGui.EndDisabled();
        ImGui.PopStyleVar();
    }

    /// The signal as it's showing now: its heads and their lamps lit, its name, its aspect in that colour, the rule and whose it is; and
    /// under them why it's at stop, and what its routes call for that its heads can't show.
    private void SignalCard(TrackSignal signal, float width)
    {
        var shown = _interlocking.Shown(signal);
        var c = CultureInfo.InvariantCulture;
        var aspect = shown.Aspect?.Name ?? "Stop";
        var notes = new List<string> { shown.Aspect is { } a ? $"Rule {a.Rule}, {shown.Rules.Name}" : shown.Rules.Name };
        if (shown.Route is { } lined && Interlocking.RouteSpeed(lined) is var speed && double.IsFinite(speed))
            notes.Add(string.Create(c, $"Diverging, {Units.Speed(speed / Units.MphPerMetrePerSecond)}"));
        if (shown.Why.Length > 0)
            notes.Add($"At stop: {shown.Why}");
        foreach (var missing in _interlocking.CantShow(signal))
            notes.Add($"Can't show {missing}");

        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var (x, room) = (at.X + S(88f), width - S(100f));
        var (title, big) = (HeadSize(25f), HeadSize(32f));
        var name = $"Signal {signal.Id}";
        // (The aspect smaller where its name's too long for the card.)
        big *= MathF.Min(1f, room / MathF.Max(1f, Canvas.TextSize(PlateFont, big, aspect).X));
        ImGui.PushFont(Regular, WordSize(12.5f));
        var heights = notes.Select(n => ImGui.CalcTextSize(n, false, room).Y + S(3f)).ToArray();
        var words = title + S(4f) + big + S(6f) + heights.Sum();
        var height = MathF.Round(MathF.Max(S(148f), words + S(24f)));
        Bevel(list, at, at + new float2(width, height), Well, true);

        var y = at.Y + (height - words) * 0.5f;
        Canvas.Text(list, PlateFont, title, new float2(x, y), Text, name);
        y += title + S(4f);
        var lamps = LampsShown(signal, shown);
        var colour = lamps.SelectMany(l => l).Select(l => l.TrimStart('f')).FirstOrDefault(l => l.Length > 0 && l[0] is 'G' or 'Y') is { } lit ? LampColour(lit[0]) : Stop;
        Canvas.Text(list, PlateFont, big, new float2(x, y), shown.Aspect is null ? Stop : colour, aspect);
        y += big + S(6f);
        for (var k = 0; k < notes.Count; k++)
        {
            ImGui.SetCursorScreenPos(new float2(x, y));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + room);
            ImGui.TextColored((k == 0 ? TextDim : Text).Float4, notes[k]);
            ImGui.PopTextWrapPos();
            y += heights[k];
        }

        ImGui.PopFont();
        DrawMast(list, signal, lamps, at + new float2(S(14f), S(12f)), new float2(S(58f), height - S(24f)));
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new float2(width, height));
    }

    /// Each head's lamps as they're lit, top head first: the display's, or red where it has none.
    private static string[][] LampsShown(TrackSignal signal, SignalShown shown)
    {
        var lamps = shown.Display?.Lamps;
        return [.. signal.Heads.Select((_, h) => new[] { lamps is null ? "R" : h < lamps.Length ? lamps[h] : "-" })];
    }

    private static Rgba LampColour(char lamp) => lamp switch { 'G' => Clear, 'Y' => Approach, 'L' => Rgba.Hex(0xE8EEF4), _ => Stop };

    /// A signal's heads on their mast, in a box: a colour light's lenses down its plate, a searchlight's one, a position light's round its
    /// target, those lit in their colours (a flashing one, flashing).
    private static void DrawMast(ImDrawListPtr list, TrackSignal signal, string[][] lamps, float2 at, float2 size)
    {
        var (middle, foot) = (at.X + size.X * 0.5f, at.Y + size.Y);
        var count = Math.Max(signal.Heads.Length, 1);
        var post = MathF.Max(2f, S(4f));
        var gap = S(4f);
        var room = (size.Y - S(26f) - gap * (count - 1)) / count;
        list.AddRectFilled(new float2(middle - post * 0.5f, at.Y + room * 0.5f), new float2(middle + post * 0.5f, foot), TextDim);
        list.AddRectFilled(new float2(middle - S(13f), foot - post), new float2(middle + S(13f), foot), TextDim);
        var edge = MathF.Max(1f, S(1.6f));
        var dark = Rgba.Lerp(Well, Text, 0.14f);
        for (var h = 0; h < signal.Heads.Length; h++)
        {
            var type = signal.Heads[h];
            var lamp = lamps[h][0];
            var flashing = lamp.StartsWith('f');
            var letter = flashing ? lamp[1..] : lamp;
            var lit = !flashing || SignalMeshes.FlashLit;
            var top = at.Y + (room + gap) * h;
            var centre = new float2(middle, top + room * 0.5f);
            if (type is SignalType.PositionLight or SignalType.ColorPositionLight)
            {
                var r = MathF.Min(room, size.X) * 0.5f;
                Plate(centre - new float2(r), centre + new float2(r), r);
                // (Its lamps as a keypad has them, 7 8 9 along the top.)
                for (var key = 1; key <= 9; key++)
                {
                    var on = letter.Length > 1 && letter.AsSpan(1).Contains((char)('0' + key));
                    if (key % 2 == 0 && type == SignalType.PositionLight || on || type == SignalType.ColorPositionLight && key != 5)
                        list.AddCircleFilled(centre + new float2(((key - 1) % 3 - 1) * r * 0.5f, (1 - (key - 1) / 3) * r * 0.5f), r * 0.17f, on && lit ? LampColour(letter[0]) : dark);
                }

                continue;
            }

            var lenses = type switch
            {
                SignalType.Searchlight => "S",
                SignalType.ColorLightTwo => "GR",
                SignalType.ColorLightFour or SignalType.DwarfFour or SignalType.DwarfTwoLunar => "GYRL",
                _ => "GYR",
            };
            var step = MathF.Min(room / (lenses.Length + 0.35f), S(20f));
            var plate = new float2(MathF.Min(step * 1.15f, size.X * 0.42f), step * (lenses.Length + 0.35f) * 0.5f);
            Plate(centre - plate, centre + plate, plate.X);
            for (var k = 0; k < lenses.Length; k++)
            {
                var on = lit && letter.Length > 0 && letter != "-" && (lenses == "S" || letter[0] == lenses[k]);
                list.AddCircleFilled(new float2(middle, centre.Y + (k - (lenses.Length - 1) * 0.5f) * step), step * 0.42f, on ? LampColour(letter[0]) : dark);
            }
        }

        void Plate(float2 min, float2 max, float round)
        {
            list.AddRectFilled(min, max, Style.Field, round);
            list.AddRect(min, max, TextDim, round, ImDrawFlags.None, edge);
        }
    }

    // --- The bottom. ---

    private enum BottomTab { Problems, Console, Pictures, Table, Statistics, Profile }

    private const BottomTab PicturesTab = BottomTab.Pictures;

    private BottomTab _bottomTab;
    private bool _bottomShown = true;

    /// Whether the route's table and its statistics were up last frame, to bring one opened from a menu to the front.
    private bool _tableWas, _statisticsWas;

    private void ShowBottom(BottomTab tab) => (_bottomTab, _bottomShown) = (tab, true);

    /// A tab put away with the panel if it's the one in front, else brought to it.
    private void ToggleBottom(BottomTab tab)
    {
        if (_bottomShown && _bottomTab == tab)
            _bottomShown = false;
        else
            ShowBottom(tab);
    }

    /// Whether the tool that's on places something that's picked by its picture.
    private bool PicturesWanted => !_selectMode && _objectsPlace && (_tool is Tool.Buildings or Tool.Signage || _tool == Tool.Lineside && _linesideMode != LinesideMode.Wire);

    /// What those pictures are of, and what their tab's called.
    private AssetKind PicturesKind => _tool switch
    {
        Tool.Buildings => AssetKindOf(_placedGroup),
        Tool.Signage => _signModel == SignMeshes.Milepost ? AssetKind.Mileposts : AssetKind.Signs,
        _ => LinesidePrefix == PolePrefix ? AssetKind.Poles : AssetKind.Lights,
    };

    private string PicturesName => PicturesKind switch
    {
        AssetKind.Signs => "Signs",
        AssetKind.Mileposts => "Mileposts",
        AssetKind.Lights => "Lights",
        AssetKind.Poles => "Utility poles",
        _ => PlacedGroupName,
    };

    private bool TabUp(BottomTab tab) => tab switch
    {
        BottomTab.Pictures => PicturesWanted,
        BottomTab.Table => _showLines,
        BottomTab.Statistics => _showStats,
        BottomTab.Profile => false,
        _ => true,
    };

    private string TabName(BottomTab tab) => tab switch
    {
        BottomTab.Problems => string.Create(CultureInfo.InvariantCulture, $"Problems {_problems.Count:N0}"),
        BottomTab.Pictures => PicturesName,
        BottomTab.Table => LinesPageName(_linesPage),
        _ => tab.ToString(),
    };

    private void DrawBottom()
    {
        // (A drop's had its frame by now: the view's input runs between one drawing and the next.)
        _assetDropped = false;
        // (Asked for by the editor's own code, or a menu.)
        if (_focusProblems)
            ShowBottom(BottomTab.Problems);
        if (_showLines && !_tableWas)
            ShowLinesPage(_linesPage);
        if (_showStats && !_statisticsWas)
            ShowBottom(BottomTab.Statistics);
        (_focusProblems, _focusContent, _tableWas, _statisticsWas) = (false, false, _showLines, _showStats);
        if (!_showLines)
            _linePick = LinePick.None;
        if (!TabUp(_bottomTab))
            _bottomTab = BottomTab.Problems;
        var (min, max) = _bottomBox;
        // (A tile held as the panel's put away is let go of all the same.)
        if (max.Y - min.Y < 1f)
        {
            AssetDrag();
            return;
        }

        BeginDock("##v4bottom", min, max, Surface, default);
        var list = ImGui.GetWindowDrawList();
        var row = S(29f);
        list.AddRectFilled(min + new float2(1f, 1f), new float2(max.X - 1f, min.Y + row), Chrome);
        var (x, font, height) = (min.X + S(10f), HeadSize(15f), S(25f));
        foreach (var tab in Enum.GetValues<BottomTab>())
        {
            if (!TabUp(tab))
                continue;
            var name = TabName(tab);
            var box = new float2(MathF.Round(Canvas.TextSize(PlateFont, font, name).X + S(24f)), height);
            var at = new float2(x, min.Y + row - height);
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"##v4tab{tab}", box))
                _bottomTab = tab;
            var on = _bottomTab == tab;
            var lit = Lit($"tab{tab}", !on && ImGui.IsItemHovered());
            if (on)
            {
                list.AddRectFilled(at, at + box, Surface);
                list.AddRectFilled(at, new float2(at.X + box.X, at.Y + S(2f)), Accent);
            }

            Centred(list, PlateFont, font, at, box, on ? Accent : Rgba.Lerp(TextDim, Text, lit), name);
            x += box.X + S(3f);
        }

        var close = new float2(S(23f), S(23f));
        if (PictureButton("##v4bottomclose", "close", new float2(max.X - S(8f) - close.X, min.Y + (row - close.Y) * 0.5f), close, "Put this panel away (Window brings it back)"))
            _bottomShown = false;

        ImGui.SetCursorScreenPos(new float2(min.X + 1f, min.Y + row));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(8f)));
        ImGui.BeginChild($"##v4bottomof{_bottomTab}", new float2(max.X - min.X - 2f, max.Y - min.Y - row - 1f), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.HorizontalScrollbar);
        ImGui.PopStyleVar();
        switch (_bottomTab)
        {
            case BottomTab.Problems: DrawProblems(); break;
            case BottomTab.Console: DrawConsole(); break;
            case BottomTab.Pictures:
                _assetKind = PicturesKind;
                AssetTiles();
                break;
            case BottomTab.Table: DrawLines(); break;
            case BottomTab.Statistics: DrawRouteStats(); break;
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
        AssetDrag();
        Grip("##v4bottomgrip", min, new float2(max.X, min.Y + S(4f)), to => _bottomHeight = Math.Clamp((max.Y - to.Y) / S(1f), 100f, 900f));
        ImGui.End();
    }

    /// The keys that open the panels used most.
    private void PanelKeys()
    {
        if (Bindings.Pressed("Editor.Hierarchy"))
            _showOutliner = !_showOutliner;
        if (Bindings.Pressed("Editor.Databases"))
        {
            if (_v5)
                ToggleBottom(BottomTab.Table);
            else if (_v4 && !_showLines)
                ShowLinesPage(_linesPage);
            else
                _showLines = !_showLines;
        }

        if (!Bindings.Pressed("Editor.Problems"))
            return;
        if (_v4)
            ToggleBottom(BottomTab.Problems);
        else
            _showProblems = !_showProblems;
    }

    /// One of the route's tables put up, its subject with it.
    private void ShowLinesPage(LinesPage page)
    {
        PickWorkspace(Workspace.Route);
        (_linesPage, _linePick, _showLines, _tableWas) = (page, LinePick.None, true, true);
        ShowBottom(BottomTab.Table);
    }
}
