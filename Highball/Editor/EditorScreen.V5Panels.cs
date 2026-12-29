using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V5's panels: the Hierarchy (what kind's listed, and a search, over tight rows), the Properties of what's selected (its name on
/// their head, in pages, every setting's name in the margin and its control beside it), and the bottom's tabs.
public sealed partial class EditorScreen
{
    // --- Forms: names in a margin, controls beside them. ---

    /// Whether what's drawn is one (the Properties), and how wide its margin is.
    private static bool _form;
    private static float FormMargin => MathF.Round(S(92f));

    /// The headings that are over a part of a form; any other names the control after it, in the margin.
    private static readonly HashSet<string> FormParts =
        ["Details", "Geometry", "Location", "OpenStreetMap", "Signalling", "Edit", "Blocks", "Signals", "Look", "Speeds by class", "Signal rules", "Routes", "Position",
            "Rotation", "Line", "Junction", "AI use", "Symbols", "Occupancy preview"];

    /// The name of what's selected, for the Properties' head.
    private static string _formName = "";

    private static void FormHeading(string title)
    {
        if (!_form)
        {
            ImGui.Dummy(new float2(0f, S(2f)));
            ImGui.TextColored(TextDim.Float4, title);
            return;
        }

        if (!FormParts.Contains(title))
        {
            FormLabel(title switch { "Track name" or "Control point name" => "Name", "Track number" => "Number", "Track type" => "Type", _ => title });
            return;
        }

        Unindented(width =>
        {
            var at = ImGui.GetCursorScreenPos();
            // (No line over the first.)
            var first = ImGui.GetCursorPosY() < S(12f);
            var room = first ? S(18f) : S(30f);
            ImGui.Dummy(new float2(width, room - ImGui.GetStyle().ItemSpacing.Y));
            var list = ImGui.GetWindowDrawList();
            if (!first)
                list.AddRectFilled(new float2(at.X, at.Y + S(6f)), new float2(at.X + width, at.Y + S(6f) + MathF.Max(1f, MathF.Floor(Scale))), StrokeStrong);
            Canvas.Text(list, Bold, S(14.5f), new float2(at.X, at.Y + room - S(19f)), Rgba.Lerp(TextDim, Text, 0.4f), title.ToUpperInvariant());
        });
    }

    /// A control's name, in the margin beside where it's about to go; over it, where it's too long for the margin.
    private static void FormLabel(string name)
    {
        var at = ImGui.GetCursorScreenPos();
        var x = at.X - FormMargin;
        ImGui.GetWindowDrawList().AddText(new float2(x, at.Y + ImGui.GetStyle().FramePadding.Y), TextDim, name);
        if (ImGui.CalcTextSize(name).X > FormMargin - S(4f))
            ImGui.Dummy(new float2(0f, ImGui.GetTextLineHeight()));
    }

    private static void FormTitle(string name, string what)
    {
        _formName = name;
        var under = _underTitle;
        _underTitle = null;
        if (what.Length > 0)
            Unindented(_ => Coloured(TextDim, what));
        under?.Invoke();
    }

    /// Words as they are ("%" and all), in a colour.
    private static void Coloured(Rgba colour, string words)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, colour.Float4);
        ImGui.Text(words);
        ImGui.PopStyleColor();
    }

    private static void FormRows((string Label, string Value)[] rows, float width)
    {
        foreach (var (label, value) in rows)
        {
            var at = ImGui.GetCursorScreenPos();
            var name = ImGui.CalcTextSize(label).X;
            var inset = MathF.Max(0f, name + S(8f) - FormMargin);
            var size = ImGui.CalcTextSize(value, false, width - inset);
            var list = ImGui.GetWindowDrawList();
            var y = at.Y + S(2f);
            list.AddText(new float2(at.X - FormMargin, y), TextDim, label);
            ImGui.SetCursorScreenPos(new float2(at.X + inset, y));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - inset);
            Coloured(Text, value);
            ImGui.PopTextWrapPos();
            ImGui.SetCursorScreenPos(at);
            ImGui.Dummy(new float2(width, MathF.Max(size.Y, ImGui.GetTextLineHeight()) + S(2f)));
        }
    }

    /// Something right across a form, its margin too.
    private static void Unindented(Action<float> draw)
    {
        ImGui.Unindent(FormMargin);
        draw(ImGui.GetContentRegionAvail().X);
        ImGui.Indent(FormMargin);
    }

    /// What can be done to what's selected, side by side right across the form.
    private static void FormActions(List<(string Name, bool Enabled, Action Do, string Tip)> actions)
    {
        Action? taken = null;
        Unindented(width =>
        {
            var gap = S(4f);
            var words = actions.Sum(a => ActionWidth(a.Name));
            var spare = (width - words - gap * (actions.Count - 1)) / actions.Count;
            for (var k = 0; k < actions.Count; k++)
            {
                var (name, enabled, act, tip) = actions[k];
                if (k > 0)
                    ImGui.SameLine(0f, gap);
                ImGui.BeginDisabled(!enabled);
                if (ActionButton($"{name}##form", new float2(MathF.Floor(ActionWidth(name) + spare), 0f)))
                    taken = act;
                ImGui.EndDisabled();
                Tip(tip);
            }
        });
        // (Done once they're all drawn: it changes what's selected.)
        taken?.Invoke();
    }

    /// A panel's head: its name, and its close button; how far down what's under it starts.
    private float PanelHeadV5(float2 min, float2 max, string name, string id, string tip, out bool shut)
    {
        var list = ImGui.GetWindowDrawList();
        var foot = MathF.Round(min.Y + HeadHeight);
        list.AddRectFilled(min, new float2(max.X, foot), Chrome);
        list.AddRectFilled(new float2(min.X, foot - MathF.Max(1f, MathF.Floor(Scale))), new float2(max.X, foot), BevelDark);
        var font = S(15.5f);
        var words = name.ToUpperInvariant();
        Canvas.Text(list, Bold, font, new float2(min.X + S(10f), MathF.Round(min.Y + (HeadHeight - Canvas.TextSize(Bold, font, words).Y) * 0.5f)), Text, words);
        var button = new float2(S(20f), S(20f));
        shut = PictureButton(id, "close", new float2(max.X - S(6f) - button.X, min.Y + S(3f)), button, tip);
        return foot;
    }

    // --- The Hierarchy. ---

    private void DrawHierarchyV5()
    {
        if (!_showOutliner)
            return;
        var (min, max) = _leftBox;
        BeginDock("##v5hierarchy", min, max, Surface, default);
        var top = PanelHeadV5(min, max, "Hierarchy", "##v5hierarchyclose", "Put this panel away (Window brings it back)", out var shut);
        if (shut)
            _showOutliner = false;
        var width = max.X - min.X - S(16f);
        var kinds = MathF.Round((width - S(6f)) * 0.52f);
        ImGui.SetCursorScreenPos(new float2(min.X + S(8f), top + S(5f)));
        ImGui.SetNextItemWidth(kinds);
        if (ImGui.BeginCombo("##v5kind", _outlineKind < 0 ? "Everything" : OutlineGroups[_outlineKind], ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("Everything", _outlineKind < 0))
                _outlineKind = -1;
            for (var g = 0; g < OutlineGroups.Length; g++)
                if (ImGui.Selectable(OutlineGroups[g], _outlineKind == g))
                    _outlineKind = g;
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, S(6f));
        FindBox("##v5find", _outlineSearch, "Find", width - kinds - S(6f));
        UpdateOutline();

        top += S(30f);
        ImGui.SetCursorScreenPos(new float2(min.X, top));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.WithAlpha(0f).Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        if (ImGui.BeginChild("##v5rows", new float2(max.X - min.X - S(4f), max.Y - top)))
            HierarchyRowsV5();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        PanelEdge(min, max);
        Grip("##v5hierarchygrip", new float2(max.X - S(4f), min.Y), max, to => _leftWidth = Math.Clamp((to.X - min.X) / S(1f), 180f, 700f));
        ImGui.End();
    }

    /// Each region, its kinds with how many of each, and in one that's open each thing: its name, what it is, how long. A click selects it,
    /// two take the view to it; a search, or one kind picked, opens what it finds. Only the rows in sight are drawn.
    private void HierarchyRowsV5()
    {
        var search = _outlineSearch.ToString().Trim();
        var (left, right) = (ImGui.GetCursorScreenPos().X, ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X);
        var (from, to) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowSize().Y);
        var (y, height, font) = (ImGui.GetCursorScreenPos().Y, MathF.Round(S(20f)), S(16f));
        var start = y;
        var list = ImGui.GetWindowDrawList();
        OutlineItem? chosen = null;
        var go = false;
        foreach (var (region, groups) in _outline)
        {
            var found = new List<OutlineItem>[groups.Length];
            for (var g = 0; g < groups.Length; g++)
                found[g] = _outlineKind >= 0 && g != _outlineKind ? [] : search.Length == 0 ? groups[g] : groups[g].FindAll(i => Matches(i, search));
            if (found.All(g => g.Count == 0))
                continue;
            var open = search.Length > 0 || !_regionsShut.Contains(region);
            if (Row($"##region{region}", 0, open, false))
            {
                if (!_regionsShut.Remove(region))
                    _regionsShut.Add(region);
            }

            Words(Bold, region, "", "", 0, Text);
            if (!open)
                continue;
            for (var g = 0; g < found.Length; g++)
            {
                if (found[g].Count == 0)
                    continue;
                open = search.Length > 0 || _outlineKind == g || _kindsOpen.Contains((region, g));
                if (Row($"##kind{g}{region}", 1, open, false) && !_kindsOpen.Remove((region, g)))
                    _kindsOpen.Add((region, g));
                Words(Regular, OutlineGroups[g], "", found[g].Count.ToString("N0", CultureInfo.InvariantCulture), 1, Text);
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
                    if (Row($"##item{g}.{k}{region}", 2, null, OutlineSelected(item)))
                        chosen = item;
                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        (chosen, go) = (item, true);
                    if (ImGui.BeginPopupContextItem())
                    {
                        if (ImGui.MenuItem("Select and go to"))
                            (chosen, go) = (item, true);
                        ImGui.EndPopup();
                    }

                    var parts = item.Label.Split(" · ");
                    Words(Regular, parts[0], parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : "", 2, Text);
                    if (parts.Length > 3)
                        Tip(item.Label);
                }

                y = foot;
            }
        }

        ImGui.SetCursorScreenPos(new float2(left, start));
        ImGui.Dummy(new float2(1f, MathF.Max(y - start, 1f)));
        if (chosen is not null)
            Choose(chosen, go);

        bool Row(string id, int depth, bool? open, bool selected)
        {
            var (at, foot) = (new float2(left, y), new float2(right, y + height));
            y += height;
            if (y < from || at.Y > to)
                return false;
            ImGui.SetCursorScreenPos(at);
            var clicked = ImGui.InvisibleButton(id, foot - at);
            if (selected || ImGui.IsItemHovered())
                list.AddRectFilled(at, foot, selected ? Style.Selection : Style.Selection.Fade(0.45f));
            if (open is not { } down)
                return clicked;
            var (x, middle, r) = (at.X + S(10f + depth * 14f), at.Y + height * 0.5f, S(2.6f));
            if (down)
                list.AddTriangleFilled(new float2(x - r, middle - r * 0.5f), new float2(x + r, middle - r * 0.5f), new float2(x, middle + r * 0.8f), TextDim);
            else
                list.AddTriangleFilled(new float2(x - r * 0.5f, middle - r), new float2(x + r * 0.8f, middle), new float2(x - r * 0.5f, middle + r), TextDim);
            return clicked;
        }

        // (On the row just made: its name, what it is dim after that, and a figure at its end.)
        void Words(ImFontPtr face, string name, string what, string figure, int depth, Rgba colour)
        {
            var top = y - height;
            if (y < from || top > to)
                return;
            var line = MathF.Round(top + (height - Canvas.TextSize(face, font, name).Y) * 0.5f);
            var (x, room) = (left + S(20f + depth * 14f), right - S(8f));
            if (figure.Length > 0)
            {
                room -= Canvas.TextSize(Regular, font, figure).X;
                Canvas.Text(list, Regular, font, new float2(room, line), TextDim, figure);
                room -= S(6f);
            }

            list.PushClipRect(new float2(left, top), new float2(room, y), true);
            Canvas.Text(list, face, font, new float2(x, line), colour, name);
            if (what.Length > 0)
                Canvas.Text(list, Regular, font, new float2(x + Canvas.TextSize(face, font, name).X + S(8f), line), TextDim, what);
            list.PopClipRect();
        }
    }

    // --- The Properties. ---

    private enum FormPage { Main, Look, Signalling, Data }

    private FormPage _formPage;

    /// The pages what's selected has: itself, how it looks, its line's signalling, what's stored of it.
    private List<(FormPage Page, string Name)> FormPages()
    {
        var pages = new List<(FormPage, string)>
        {
            (FormPage.Main, Selected.Kind switch
            {
                SelKind.Run => "TRACK", SelKind.Joint => "JOINT", SelKind.Circuit => "CIRCUIT", SelKind.Area => "SURFACE",
                _ => Selected.Kind.ToString().ToUpperInvariant(),
            }),
        };
        if (Selected.Kind == SelKind.None)
            return pages;
        if (Selected.Kind == SelKind.Run)
            pages.Add((FormPage.Look, "LOOK"));
        if (Selected.Kind == SelKind.Junction || SelectedLine().Length > 0)
            pages.Add((FormPage.Signalling, "SIGNALLING"));
        if (Selected.Kind is SelKind.Node or SelKind.Run or SelKind.Junction or SelKind.Joint or SelKind.Signal or SelKind.Object)
            pages.Add((FormPage.Data, "DATA"));
        return pages;
    }

    private void DrawPropertiesV5()
    {
        if (_focusInspector)
            (_focusInspector, _showInspector) = (false, true);
        if (!_showInspector)
            return;
        var (min, max) = _rightBox;
        BeginDock("##v5properties", min, max, Surface, default);
        var shown = SelectionShown;
        var selected = Selected.Kind != SelKind.None;
        if (!shown)
            _formName = "";
        // (The pages first: they name what's on the head.)
        var pages = shown ? FormPages() : [];
        var top = MathF.Round(min.Y + HeadHeight);
        if (pages.Count > 1)
        {
            var page = pages.Exists(p => p.Page == _formPage) ? _formPage : FormPage.Main;
            top = Tabs("##v5page", new float2(min.X + S(4f), top), max.X, [.. pages.Select(p => p.Name)], pages.FindIndex(p => p.Page == page), k => _formPage = pages[k].Page, S(26f));
            ImGui.GetWindowDrawList().AddRectFilled(new float2(min.X, top), new float2(max.X, top + MathF.Max(1f, MathF.Floor(Scale))), StrokeStrong);
        }

        if (shown)
        {
            var page = pages.Exists(p => p.Page == _formPage) ? _formPage : FormPage.Main;
            ImGui.SetCursorScreenPos(new float2(min.X + S(4f), top + S(1f)));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.WithAlpha(0f).Float4);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(6f), S(7f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, S(8f));
            ImGui.BeginChild($"##v5of{Selected.Kind}{page}", new float2(max.X - min.X - S(6f), max.Y - top - S(1f)), ImGuiChildFlags.AlwaysUseWindowPadding);
            ImGui.PopStyleVar(2);
            _form = true;
            ImGui.Indent(FormMargin);
            switch (page)
            {
                case FormPage.Signalling: DrawOperationsTab(); break;
                case FormPage.Data when Selected.Kind != SelKind.Run: Unindented(StoredData); break;
                default:
                    _underTitle = Selected.Kind == SelKind.Run ? null : SelectionActions;
                    DrawInspector();
                    _underTitle = null;
                    if (Selected.Kind == SelKind.Object && page == FormPage.Main)
                        DrawObjectTab();
                    break;
            }

            ImGui.Unindent(FormMargin);
            _form = false;
            ImGui.Dummy(new float2(0f, S(8f)));
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        PanelHeadV5(min, max, _formName.Length > 0 ? _formName : "Properties", "##v5unselect", shown ? "Clear the selection (Esc)" : "Put this panel away (Window brings it back)", out var shut);
        if (selected && shown)
        {
            var button = new float2(S(20f), S(20f));
            var at = new float2(max.X - S(6f) - button.X * 2f - S(3f), min.Y + S(3f));
            if (PictureButton("##v5selectionmenu", "more", at, button, Keyed("What else can be done to it", "Editor.SelectionMenu")))
                _openSelectionMenu = true;
            at.X -= button.X + S(3f);
            if (PictureButton("##v5focus", "focus", at, button, Keyed("Fly to it", "Editor.Focus")))
                FocusSelection();
        }

        PanelEdge(min, max);
        Grip("##v5propertiesgrip", min, new float2(min.X + S(4f), max.Y), to => _rightWidth = Math.Clamp((max.X - to.X) / S(1f), 260f, 700f));
        ImGui.End();
        if (!shut)
            return;
        if (!shown)
        {
            _showInspector = false;
            return;
        }

        ClearSelection();
        (_bridgePicked, _roadBridgePicked, _spanPicked) = (null, null, null);
        ClearWall();
        ClearOutline();
        ClearTunnel();
        _fencePicked = null;
    }

    /// The track selected, a page at a time: what it is and where it runs; how it looks; what's known of it elsewhere.
    private void RunPagesV5(List<TrackSegment> run, TrackNode a, TrackNode b, (string, string)[] geometry, OsmRail? osm, double? osmLimit, Action osmRows,
        (double X, double Z) at, TrackSegment middle, float width)
    {
        switch (_formPage)
        {
            case FormPage.Look:
                LookRows(run, width);
                return;
            case FormPage.Data:
                osmRows();
                Unindented(StoredData);
                return;
        }

        TrackTypeRows(run, width);
        TrackNameRows(run, osm?.Name, width);
        TrackNumberRows(run, osm?.TrackRef, width);
        SpeedLimitRows(run, osmLimit, width);
        RideRows(run, width);
        BufferStopRows(a, b);
        Heading("Geometry");
        Rows("##track", geometry, width);
        ShapeRows(run, width);
        SelectionActions();
        RuleSetRows(run, RuleSets.ForOperator(osm?.Operator), width);
        RunSpeedRows(run, width);
        Location(at, _world.Track.ProfileOf(middle).HeightAt(0.5), width);
    }

    // --- Tabs, and the bottom. ---

    /// Tabs side by side, the one that's up underlined in the accent; how far down what's under them starts.
    private static float Tabs(string id, float2 at, float right, string[] names, int up, Action<int> pick, float height)
    {
        var list = ImGui.GetWindowDrawList();
        var font = S(14.5f);
        var foot = MathF.Round(at.Y + height);
        for (var k = 0; k < names.Length; k++)
        {
            var box = new float2(MathF.Round(Canvas.TextSize(Regular, font, names[k]).X + S(20f)), foot - at.Y);
            if (at.X + box.X > right)
                box.X = MathF.Max(right - at.X, 1f);
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"{id}{k}", box))
                pick(k);
            var on = k == up;
            if (on)
            {
                list.AddRectFilled(at, at + box, Surface.WithAlpha(1f));
                list.AddRectFilled(new float2(at.X, foot - S(2f)), new float2(at.X + box.X, foot), Accent);
            }

            Centred(list, Regular, font, at, box, on ? Text : ImGui.IsItemHovered() ? Rgba.Lerp(TextDim, Text, 0.6f) : TextDim, names[k]);
            at.X += box.X;
        }

        return foot;
    }

    private bool _profileWas;

    private void DrawBottomV5()
    {
        // (A drop's had its frame by now: the view's input runs between one drawing and the next.)
        _assetDropped = false;
        // (Asked for by the editor's own code, a tool or a menu.)
        if (_focusProblems)
            ShowBottom(BottomTab.Problems);
        (_focusProblems, _focusContent) = (false, false);
        Follow(_showLines, _tableWas, BottomTab.Table);
        Follow(_showStats, _statisticsWas, BottomTab.Statistics);
        Follow(_showProfile, _profileWas, BottomTab.Profile);
        if (_bottomTab == BottomTab.Pictures && !PicturesWanted)
            _bottomTab = BottomTab.Problems;

        var (min, max) = _bottomBox;
        if (max.Y - min.Y >= 1f)
            DrawBottomTabs(min, max);
        // (A tile held as the panel's put away is let go of all the same.)
        else
            AssetDrag();

        _showLines = _tableWas = _bottomShown && _bottomTab == BottomTab.Table;
        _showStats = _statisticsWas = _bottomShown && _bottomTab == BottomTab.Statistics;
        _showProfile = _profileWas = _bottomShown && _bottomTab == BottomTab.Profile;
        if (!_showLines)
            _linePick = LinePick.None;

        void Follow(bool shown, bool was, BottomTab tab)
        {
            if (shown && !was)
                ShowBottom(tab);
            else if (!shown && was && _bottomTab == tab)
                _bottomTab = BottomTab.Problems;
        }
    }

    private void DrawBottomTabs(float2 min, float2 max)
    {
        BeginDock("##v5bottom", min, max, Surface, default);
        var list = ImGui.GetWindowDrawList();
        var head = MathF.Round(min.Y + HeadHeight);
        list.AddRectFilled(min, new float2(max.X, head), Chrome);
        list.AddRectFilled(new float2(min.X, head - MathF.Max(1f, MathF.Floor(Scale))), new float2(max.X, head), BevelDark);
        var tabs = new List<(BottomTab Tab, string Name)>
        {
            (BottomTab.Problems, string.Create(CultureInfo.InvariantCulture, $"PROBLEMS {_problems.Count:N0}")), (BottomTab.Console, "CONSOLE"),
            (BottomTab.Profile, "GRADE PROFILE"), (BottomTab.Table, "ROUTE TABLES"),
        };
        if (_bottomTab == BottomTab.Statistics)
            tabs.Add((BottomTab.Statistics, "STATISTICS"));
        if (PicturesWanted)
            tabs.Add((BottomTab.Pictures, PicturesName.ToUpperInvariant()));
        Tabs("##v5tab", new float2(min.X + S(4f), min.Y), max.X - S(30f), [.. tabs.Select(t => t.Name)], tabs.FindIndex(t => t.Tab == _bottomTab), k => _bottomTab = tabs[k].Tab, HeadHeight);
        var button = new float2(S(20f), S(20f));
        if (PictureButton("##v5bottomclose", "close", new float2(max.X - S(6f) - button.X, min.Y + S(3f)), button, "Put this panel away (Window brings it back)"))
            _bottomShown = false;

        ImGui.SetCursorScreenPos(new float2(min.X, head));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Clear.WithAlpha(0f).Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(6f)));
        ImGui.BeginChild($"##v5bottomof{_bottomTab}", new float2(max.X - min.X, max.Y - head), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.HorizontalScrollbar);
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
            case BottomTab.Profile:
                // (As tall as the panel's room, shared out between its three parts.)
                var room = ImGui.GetContentRegionAvail();
                ProfileLegend(room.X);
                var tall = MathF.Max(room.Y - ImGui.GetTextLineHeight() - ImGui.GetStyle().ItemSpacing.Y * 3f, S(150f));
                ProfileGraphs(room.X, MathF.Floor(tall * 0.56f), MathF.Floor(tall * 0.12f), MathF.Floor(tall * 0.32f));
                break;
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
        AssetDrag();
        PanelEdge(min, max);
        Grip("##v5bottomgrip", min, new float2(max.X, min.Y + S(4f)), to => _bottomHeight = Math.Clamp((max.Y - to.Y) / S(1f), 100f, 900f));
        ImGui.End();
    }
}
