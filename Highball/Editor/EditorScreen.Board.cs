using Brutal.ImGuiApi;
using Highball.Screens;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Dispatching tool: the dispatch board's pages (BoardPages) drawn by hand, all in one window laid out as the editor is. Along its top, a
/// new page, one drafted (BoardLayout, from a copy of the route's track read whole on a worker), the one shown drafted again, and Fit; the
/// page shown, on its grid; down its right the Outliner (every page under its railroad and division, the one shown opened to what's on
/// it, then what's near the camera on no page yet: hovered, lit in the world; clicked or dragged, carried to the page and put down) and
/// the Inspector (what's picked, or the page).
///
/// On the page an item clicked is picked, Shift adds to it; what's picked is dragged together, the ends of track joined to it following
/// (Alt leaves them); an end's handle stretches it. Right-click for a menu; Delete throws away; the background or the middle button
/// drags the page round, the wheel zooms. Track clicked in the world picks its item. Each change is a step to undo, and saved at once.
public sealed partial class EditorScreen
{
    private List<BoardPage>? _boardPages;
    private int _boardPage;
    private readonly BoardView _boardView = new();
    private int _boardItem = -1;

    /// Everything picked on the page (by place in its items), _boardItem the last of them.
    private readonly HashSet<int> _boardPicked = [];

    /// A drag on the page: moving what's picked, or stretching one end of a track; where it began, the items as they were, the pages
    /// before it (to undo).
    private enum BoardDrag { None, Move, End0, End1 }

    private BoardDrag _boardDrag;
    private float2 _boardDragFrom;
    private List<BoardItem> _boardDragItems = [];
    private List<BoardPage>? _boardBefore;

    /// Whether the page's background is held (dragged, the page goes with it); how big the page is on screen.
    private bool _boardPan;
    private float2 _boardArea;

    /// What's near the camera on no page yet: a circuit (its segments), a control point signal, or a controlled switch (its ways).
    private enum BoardEntryKind { Circuit, Signal, Switch }

    private sealed record BoardEntry(BoardEntryKind Kind, int Id, string Text, int[] Segments, (double X, double Z) At);

    private List<BoardEntry> _boardEntries = [];
    private double _boardEntriesAt = double.NegativeInfinity;
    private BoardEntry? _boardHoverEntry, _boardCarried;
    private bool _boardCarryDragged;

    /// The whole route's track read on a worker, for drafts, and its layout.
    private Task<(TrackNetwork Copy, BoardLayout Layout)>? _boardCopy;

    /// What's to be done once it's read, and the page to be drafted again.
    private enum BoardWant { None, Draft, Redraft }

    private BoardWant _boardWants;
    private int _boardRedraft;

    /// Each page's subdivision, worked out again when its items are added to or taken from, or till its track's read in (a page renamed
    /// or undone is a new one).
    private readonly Dictionary<BoardPage, (int Count, string Region)> _boardSubdivisionOf = new(ReferenceEqualityComparer.Instance);

    private List<BoardPage> BoardPagesNow => _boardPages ??= OpenBoardPages();

    /// The route's board pages as read; or, where its file can't be read, none, its file copied aside first (logged), so what's saved
    /// over it can't lose what was in it.
    private List<BoardPage> OpenBoardPages()
    {
        if (BoardPages.TryLoad(_world.Track.RouteFolder) is { } pages)
            return pages;
        if (RailWerkz.Core.IO.Files.KeepAside(BoardPages.FileOf(_world.Track.RouteFolder)) is { } aside)
            RailWerkz.Core.Logging.Log.Warn($"Board pages: couldn't be read; the file's kept as it was in {aside}");
        return [];
    }

    private BoardPage? PageShown => BoardPagesNow.Count > 0 ? BoardPagesNow[Math.Clamp(_boardPage, 0, BoardPagesNow.Count - 1)] : null;

    private static List<BoardPage> Copy(List<BoardPage> pages) => [.. pages.Select(p => p with { Items = [.. p.Items] })];

    /// The pages changed as one step to undo, and saved.
    private void ChangeBoard(Action<List<BoardPage>> change, List<BoardPage>? before = null)
    {
        before ??= Copy(BoardPagesNow);
        change(BoardPagesNow);
        Keep(new EditStep(null, null, Board: (before, Copy(BoardPagesNow))));
        BoardPages.Save(_world.Track.RouteFolder, BoardPagesNow);
    }

    /// The pages put back as they were before a step, or after it (undo, redo).
    private void PutBoard(List<BoardPage> pages)
    {
        _boardPages = Copy(pages);
        PickBoard(-1);
        BoardPages.Save(_world.Track.RouteFolder, _boardPages);
    }

    /// One item picked, alone (-1: none).
    private void PickBoard(int index)
    {
        _boardPicked.Clear();
        _boardItem = index;
        if (index >= 0)
            _boardPicked.Add(index);
    }

    /// A page shown, nothing on it picked.
    private void ShowBoardPage(int page)
    {
        _boardPage = page;
        PickBoard(-1);
    }

    // --- The tool's window. ---

    /// Whether the board's window is open: from when it's asked for till its own close button's clicked (another tool taken up leaves it
    /// open; working in it takes the Board tool up again).
    private bool _boardOpen;

    private void DrawBoardWindow()
    {
        var (min, max) = _viewport;
        var size = max - min;
        // (Big enough for its page and its panels to show all that's in them; never past the view.)
        var asked = new float2(Math.Min(S(1210f), size.X - S(16f)), Math.Min(S(720f), size.Y - S(16f)));
        ImGui.SetNextWindowPos(min + (size - asked) * 0.5f, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(asked, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new float2(Math.Min(S(640f), size.X), Math.Min(S(260f), size.Y)), size);
        var shown = true;
        var open = ImGui.Begin("Dispatching###boardwindow", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!shown)
        {
            _boardOpen = false;
            if (_tool == Tool.Board)
                SetTool(Tool.Look);
        }
        else if (_tool != Tool.Board && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            SetTool(Tool.Board);
        if (open)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(5f)));
            BoardToolbar();
            var (room, side, gap) = (ImGui.GetContentRegionAvail(), S(300f), S(8f));
            if (ImGui.BeginChild("##boardpage", new float2(room.X - side - gap, room.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                DrawBoardPage();
            ImGui.EndChild();
            ImGui.SameLine(0f, gap);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, gap));
            ImGui.BeginGroup();
            var top = MathF.Floor((room.Y - gap) * 0.5f);
            BoardPane("Outliner", new float2(side, top), BoardOutliner);
            BoardPane("Inspector", new float2(side, room.Y - gap - top), BoardInspector);
            ImGui.EndGroup();
            ImGui.PopStyleVar();
            ImGui.PopStyleVar(2);
        }

        ImGui.End();
    }

    /// One of the window's panels, as the editor's own are: its name on a tab along its top, what's in it under that with room round it.
    private static void BoardPane(string name, float2 size, Action draw)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel.Float4);
        var shown = ImGui.BeginChild($"##boardpane{name}", size, ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar();
        if (shown)
        {
            var list = ImGui.GetWindowDrawList();
            var (at, height) = (ImGui.GetWindowPos(), S(28f));
            var words = ImGui.CalcTextSize(name);
            list.AddRectFilled(at, at + new float2(size.X, height), Chrome);
            list.AddRectFilled(at, at + new float2(words.X + S(20f), height), Panel);
            list.AddText(at + new float2(S(10f), (height - words.Y) * 0.5f), Text, name);
            ImGui.SetCursorPos(new float2(0f, height));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(8f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            if (ImGui.BeginChild("##in", new float2(size.X, size.Y - height), ImGuiChildFlags.AlwaysUseWindowPadding))
                draw();
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    /// A new page; one drafted; Fit.
    private void BoardToolbar()
    {
        if (ImGui.Button("New page"))
        {
            ChangeBoard(p => p.Add(new BoardPage($"Page {p.Count + 1}", [])));
            ShowBoardPage(BoardPagesNow.Count - 1);
        }

        ImGui.SameLine();
        BoardDraftButtons();
        ImGui.SameLine();
        ImGui.BeginDisabled(PageShown is null);
        if (ImGui.Button("Fit"))
            _boardViewOf = -1;
        ImGui.EndDisabled();
    }

    // --- Its Outliner and Inspector. ---

    private const ImGuiTreeNodeFlags BoardBranch = ImGuiTreeNodeFlags.SpanAvailWidth;
    private const ImGuiTreeNodeFlags BoardLeaf = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;

    /// The pages, under their railroad and division, each opened to what's on it; then what's on none.
    private void BoardOutliner()
    {
        var pages = BoardPagesNow;
        var subdivisionOf = pages.Select(p => _boardSubdivisionOf.TryGetValue(p, out var known) && known.Count == p.Items.Count && known.Region.Length > 0 ? known.Region
            : (_boardSubdivisionOf[p] = (p.Items.Count, BoardPages.SubdivisionOf(p, _world.Track))).Region).ToList();
        _boardPage = Math.Clamp(_boardPage, 0, Math.Max(0, pages.Count - 1));
        foreach (var (heading, group) in BoardPages.ByDivision(subdivisionOf, SubdivisionTable))
        {
            if (!ImGui.TreeNodeEx($"{heading}###boarddivision{heading}", BoardBranch | ImGuiTreeNodeFlags.DefaultOpen))
                continue;
            foreach (var k in group)
            {
                var chosen = k == _boardPage && _boardPicked.Count == 0 ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None;
                var open = ImGui.TreeNodeEx($"{pages[k].Name}###boardpage{k}", BoardBranch | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | chosen);
                if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                    ShowBoardPage(k);
                if (!open)
                    continue;
                foreach (var (kind, name) in (ReadOnlySpan<(BoardItemKind, string)>)[(BoardItemKind.Track, "Track"), (BoardItemKind.Signal, "Signals"), (BoardItemKind.Label, "Labels")])
                    BoardOutlineItems(k, kind, name);
                ImGui.TreePop();
            }

            ImGui.TreePop();
        }

        if (ImGui.GetTime() - _boardEntriesAt > 1.0)
            FindBoardEntries();
        _boardHoverEntry = _boardCarried;
        if (_boardEntries.Count == 0 || !ImGui.TreeNodeEx($"Not on a page ({_boardEntries.Count})###boardunplaced", BoardBranch | ImGuiTreeNodeFlags.DefaultOpen))
            return;
        foreach (var (kind, name) in (ReadOnlySpan<(BoardEntryKind, string)>)[(BoardEntryKind.Circuit, "Track"), (BoardEntryKind.Switch, "Switches"), (BoardEntryKind.Signal, "Signals")])
        {
            var count = _boardEntries.Count(e => e.Kind == kind);
            if (count == 0 || !ImGui.TreeNodeEx($"{name} ({count})###boardunplaced{kind}", BoardBranch | ImGuiTreeNodeFlags.DefaultOpen))
                continue;
            foreach (var entry in _boardEntries)
                if (entry.Kind == kind)
                {
                    var carried = _boardCarried is { } held && held.Kind == entry.Kind && held.Id == entry.Id;
                    ImGui.TreeNodeEx($"{entry.Text}###boardentry{entry.Kind}{entry.Id}", BoardLeaf | (carried ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None));
                    if (ImGui.IsItemClicked())
                    {
                        (_boardCarried, _boardCarryDragged) = (carried ? null : entry, false);
                        if (!carried)
                            GoTo(entry.At);
                    }
                    if (ImGui.IsItemHovered())
                        _boardHoverEntry = entry;
                    if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                        (_boardCarried, _boardCarryDragged) = (entry, true);
                }

            ImGui.TreePop();
        }

        ImGui.TreePop();
    }

    /// One kind of the things on a page; one clicked is picked, its page shown, brought into view.
    private void BoardOutlineItems(int page, BoardItemKind kind, string name)
    {
        var items = BoardPagesNow[page].Items;
        var count = items.Count(i => i.Kind == kind);
        if (count == 0 || !ImGui.TreeNodeEx($"{name} ({count})###boarditems{page}{kind}", BoardBranch))
            return;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Kind != kind)
                continue;
            var chosen = page == _boardPage && _boardPicked.Contains(i) ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None;
            ImGui.TreeNodeEx($"{NameOf(items[i])}###boarditem{page}_{i}", BoardLeaf | chosen);
            if (!ImGui.IsItemClicked())
                continue;
            if (page == _boardPage && ImGui.GetIO().KeyShift)
            {
                if (!_boardPicked.Remove(i))
                    _boardPicked.Add(i);
                _boardItem = _boardPicked.Count > 0 ? _boardPicked.Last() : -1;
                continue;
            }

            if (page != _boardPage)
                ShowBoardPage(page);
            PickBoard(i);
            var unit = BoardCanvas.Unit(_boardView);
            var (across, down) = (_boardArea.X / unit, _boardArea.Y / unit);
            var (x, y) = (items[i].X0 - _boardView.Pan.X, items[i].Y0 - _boardView.Pan.Y);
            if (_boardViewOf == _boardPage && (x < 0f || y < 0f || x > across || y > down))
                _boardView.Pan = new float2(items[i].X0 - across * 0.5f, items[i].Y0 - down * 0.5f);
        }

        ImGui.TreePop();
    }

    /// An item's name: its signal's or switch's number, a label's words, or its track's name and how long it is.
    private string NameOf(BoardItem item)
    {
        if (item.Kind == BoardItemKind.Signal)
            return $"Signal {item.Signal}";
        if (item.Kind == BoardItemKind.Label)
            return item.Text;
        if (item.Junction >= 0)
            return $"Switch {item.Junction}, {(item.Route == 0 ? "normal" : "reverse")}";
        var on = item.Segments.Select(id => _world.Track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>().ToList();
        var name = on.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Track";
        return on.Count > 0 ? $"{name}  {Distance(on.Sum(s => s.Part.Length))}" : name;
    }

    /// What's picked, or with nothing picked the page shown.
    private void BoardInspector()
    {
        if (PageShown is not { } page)
            return;
        var width = ImGui.GetContentRegionAvail().X;
        if (_boardPicked.Count == 0)
            BoardPageSection(page, width);
        else
            BoardItemSection(page, width);
    }

    // --- The subdivisions. ---

    private Dictionary<string, SubdivisionInfo>? _subdivisions;

    private Dictionary<string, SubdivisionInfo> SubdivisionTable => _subdivisions ??= Subdivisions.Load(_world.Track.RouteFolder);

    private static Dictionary<string, SubdivisionInfo> Copy(Dictionary<string, SubdivisionInfo> table) => new(table, StringComparer.OrdinalIgnoreCase);

    /// A subdivision's railroad, division, milepost letters or PTC changed: a step to undo, saved.
    private void ChangeSubdivision(SubdivisionInfo info)
    {
        var before = Copy(SubdivisionTable);
        SubdivisionTable[info.Name] = info;
        Keep(new EditStep(null, null, Subdivisions: (before, Copy(SubdivisionTable))));
        Subdivisions.Save(_world.Track.RouteFolder, SubdivisionTable);
    }

    /// The table put back as it was before a step, or after it (undo, redo).
    private void PutSubdivisions(Dictionary<string, SubdivisionInfo> table)
    {
        _subdivisions = Copy(table);
        Subdivisions.Save(_world.Track.RouteFolder, _subdivisions);
    }

    /// The page shown: its name, its subdivision (picked, or the one most of its track is named), and that subdivision's railroad,
    /// division and milepost letters.
    private void BoardPageSection(BoardPage shown, float width)
    {
        var at = BoardPagesNow.IndexOf(shown);
        Title(shown.Name, "Page");
        Field("Name", ref width);
        if (TextBox($"boardpagename{at}", shown.Name, width, 64) is { Length: > 0 } renamed && renamed != shown.Name)
            ChangeBoard(p => p[at] = p[at] with { Name = renamed });

        var names = new SortedSet<string>(SubdivisionTable.Keys, StringComparer.OrdinalIgnoreCase);
        if (_boardCopy is { IsCompletedSuccessfully: true } read)
            names.UnionWith(read.Result.Layout.Lines.Select(l => l.Subdivision).Where(n => n.Length > 0));
        foreach (var page in BoardPagesNow)
            if (page.Subdivision.Length > 0)
                names.Add(page.Subdivision);
        var now = BoardPages.SubdivisionOf(shown, _world.Track);
        Field("Subdivision");
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##pagesubdivision", now))
        {
            foreach (var name in names)
                if (ImGui.Selectable($"{name}##pagesub{name}", name == now) && name != shown.Subdivision)
                    ChangeBoard(p => p[at] = p[at] with { Subdivision = name });
            ImGui.EndCombo();
        }

        if (now.Length > 0)
            BoardSubdivisionSection(now, width + S(96f));
        if (!ImGui.Button("Delete page", new float2(-1f, 0f)))
            return;
        ChangeBoard(p => p.RemoveAt(at));
        ShowBoardPage(Math.Max(0, at - 1));
        _boardViewOf = -1;
    }

    /// A field's label, what it's for beside it (as wide as is left: width, the first of them).
    private static void Field(string label)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, label);
        ImGui.SameLine(S(106f));
    }

    private static void Field(string label, ref float width)
    {
        width -= S(96f);
        Field(label);
    }

    private void BoardSubdivisionSection(string now, float width)
    {
        var info = SubdivisionTable.TryGetValue(now, out var known) ? known : new SubdivisionInfo(now);
        Field("Railroad", ref width);
        if (TextBox($"subrailroad{info.Name}", info.Railroad, width, 32) is { } railroad && railroad != info.Railroad)
            ChangeSubdivision(info with { Railroad = railroad.Trim() });
        Field("Division");
        if (TextBox($"subdivision{info.Name}", info.Division, width, 48) is { } division && division != info.Division)
            ChangeSubdivision(info with { Division = division.Trim() });
        Field("MP letters");
        if (TextBox($"subprefix{info.Name}", info.Prefix, width, 8) is { } prefix && prefix != info.Prefix)
            ChangeSubdivision(info with { Prefix = prefix.Trim().ToUpperInvariant() });
        Field("PTC");
        var ptc = info.Ptc;
        if (ImGui.Checkbox($"##subptc{info.Name}", ref ptc))
            ChangeSubdivision(info with { Ptc = ptc });
    }

    /// The route's track read whole on a worker, and laid out.
    private Task<(TrackNetwork Copy, BoardLayout Layout)> ReadBoardCopy()
    {
        var (folder, regions) = (_world.Track.RouteFolder, _world.Regions);
        return Task.Run(() =>
        {
            var copy = new TrackNetwork(folder, regions);
            copy.Open();
            copy.ReadAll();
            return (copy, BoardLayout.Build(copy));
        });
    }

    /// Draft: a page laid out, or all of them, added. Redraft: the page shown laid out again, what's been done to it by hand kept. The
    /// track's read anew for each, as it is now.
    private void BoardDraftButtons()
    {
        _boardCopy ??= ReadBoardCopy();
        ImGui.BeginDisabled(!_boardCopy.IsCompleted);
        if (ImGui.Button("Draft"))
            (_boardCopy, _boardWants) = (ReadBoardCopy(), BoardWant.Draft);
        ImGui.SameLine();
        ImGui.BeginDisabled(PageShown?.Had is null);
        if (ImGui.Button("Redraft"))
            (_boardCopy, _boardWants, _boardRedraft) = (ReadBoardCopy(), BoardWant.Redraft, _boardPage);
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        if (_boardCopy.IsCompleted && _boardWants != BoardWant.None)
        {
            if (_boardCopy.IsCompletedSuccessfully && _boardWants == BoardWant.Draft)
                ImGui.OpenPopup("##boarddraft");
            else if (_boardCopy.IsCompletedSuccessfully)
                RedraftBoard(_boardRedraft);
            _boardWants = BoardWant.None;
        }

        if (!ImGui.BeginPopup("##boarddraft"))
            return;
        List<BoardPage>? drafted = null;
        if (_boardCopy is { IsCompletedSuccessfully: true } read)
        {
            var (copy, layout) = read.Result;
            var names = layout.Lines.Select(l => l.Name).Where(n => n.Length > 0).Distinct().ToList();
            foreach (var name in names)
                if (ImGui.MenuItem(name))
                    drafted = layout.Pages(copy, name, SubdivisionTable);
            if (names.Count > 1)
            {
                ImGui.Separator();
                if (ImGui.MenuItem("All of them"))
                    drafted = layout.Pages(copy, null, SubdivisionTable);
            }
        }

        ImGui.EndPopup();
        if (drafted is not { Count: > 0 })
            return;
        ChangeBoard(p => p.AddRange(drafted));
        ShowBoardPage(BoardPagesNow.Count - drafted.Count);
        _boardViewOf = -1;
    }

    /// A page drafted again: as its subdivision's drafted now, or the one with the most of its track.
    private void RedraftBoard(int at)
    {
        if (at >= BoardPagesNow.Count || BoardPagesNow[at].Had is null)
            return;
        var (copy, layout) = _boardCopy!.Result;
        var page = BoardPagesNow[at];
        var of = BoardPages.SubdivisionOf(page, copy);
        var fresh = layout.Pages(copy, null, SubdivisionTable).OrderByDescending(p => p.Subdivision == of).ThenByDescending(p => BoardPages.Shared(page, p)).FirstOrDefault();
        if (fresh is null || BoardPages.Shared(page, fresh) == 0)
            return;
        ChangeBoard(p => p[at] = BoardPages.Redrafted(page, fresh));
        PickBoard(-1);
        _boardEntriesAt = double.NegativeInfinity;
    }

    /// The circuits, control point signals and controlled switches read in near the camera that are on no page, nearest first.
    private void FindBoardEntries()
    {
        _boardEntriesAt = ImGui.GetTime();
        _boardEntries = [];
        if (_world.Terrain is not { } terrain)
            return;
        var track = _world.Track;
        var (segments, signals, junctions) = (new HashSet<int>(), new HashSet<int>(), new HashSet<int>());
        foreach (var item in BoardPagesNow.SelectMany(p => p.Items))
        {
            segments.UnionWith(item.Segments);
            if (item.Kind == BoardItemKind.Signal)
                signals.Add(item.Signal);
            if (item.Junction >= 0)
                junctions.Add(item.Junction);
        }

        var camera = terrain.Source.ToRoute(_camera.X, _camera.Z);
        double Far((double X, double Z) p) => (p.X - camera.X) * (p.X - camera.X) + (p.Z - camera.Z) * (p.Z - camera.Z);
        var entries = new List<(double Far, BoardEntry Entry)>();
        var seen = new HashSet<int>();
        foreach (var segment in track.Segments.Values)
        {
            if (BoardLayout.IsOff(segment) || Far(segment.Part.At(0.5)) > 6000.0 * 6000.0)
                continue;
            var circuit = track.CircuitOf(segment);
            if (!seen.Add(circuit.Key))
                continue;
            var shown = circuit.Segments.Where(s => !BoardLayout.IsOff(s)).ToList();
            var plain = shown.Where(s => !track.IsLeg(s)).ToList();
            var own = plain.Count > 0 ? plain : shown;
            if (own.Any(s => segments.Contains(s.Id)))
                continue;
            var bounds = circuit.Joints.SelectMany(j => track.SignalsAt(j)).Select(s => s.Id).Distinct().OrderBy(i => i).Take(2).ToList();
            var name = own.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Track";
            var between = bounds.Count > 0 ? $"  S{string.Join("–S", bounds)}" : "";
            var middle = own[own.Count / 2].Part.At(0.5);
            entries.Add((Far(middle), new BoardEntry(BoardEntryKind.Circuit, circuit.Key, $"{name}  {Distance(circuit.Length)}{between}", [.. own.Select(s => s.Id)], middle)));
        }

        foreach (var signal in track.Signals.Values)
            if (signal.Kind == SignalKind.Controlled && !signals.Contains(signal.Id) && track.Nodes.TryGetValue(signal.Joint, out var joint) && Far((joint.X, joint.Z)) < 6000.0 * 6000.0)
                entries.Add((Far((joint.X, joint.Z)), new BoardEntry(BoardEntryKind.Signal, signal.Id, $"Signal {signal.Id}", [], (joint.X, joint.Z))));
        foreach (var junction in track.Junctions.Values)
            if (junction.Controlled && junction.Kind != JunctionKind.Diamond && !junctions.Contains(junction.Id) && Far(_world.Track.WhereIs(junction)) < 6000.0 * 6000.0)
                entries.Add((Far(_world.Track.WhereIs(junction)), new BoardEntry(BoardEntryKind.Switch, junction.Id,
                    $"Switch {junction.Id}{(junction.Name is { Length: > 0 } n ? $"  {n}" : "")}", [.. junction.Legs], _world.Track.WhereIs(junction))));
        _boardEntries = [.. entries.OrderBy(e => e.Far).Select(e => e.Entry)];
    }

    /// What's picked: a track's circuit, a label's text and colour, which way a signal faces; thrown away.
    private void BoardItemSection(BoardPage page, float width)
    {
        if (_boardPicked.Count == 1 && _boardItem >= 0 && _boardItem < page.Items.Count)
            BoardOneItem(page, width);
        else
            Title($"{_boardPicked.Count} picked", page.Name);
        if (ImGui.Button("Delete##boarditem", new float2(width, 0f)))
            DeleteBoardItems();
    }

    private void BoardOneItem(BoardPage page, float width)
    {
        var item = page.Items[_boardItem];
        var at = BoardPagesNow.IndexOf(page);
        var index = _boardItem;
        void Change(BoardItem changed) => ChangeBoard(p => p[at].Items[index] = changed);
        Title(NameOf(item), item.Kind == BoardItemKind.Track ? item.Junction >= 0 ? "Switch" : "Track" : item.Kind.ToString());
        var on = item.Segments.Select(id => _world.Track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>().ToList();
        if (item.Kind == BoardItemKind.Track && on.Count > 0)
        {
            var circuit = _world.Track.CircuitOf(on[0]);
            var signals = circuit.Joints.SelectMany(j => _world.Track.SignalsAt(j)).Select(s => s.Id).Distinct().Order().ToList();
            Rows("##boardtrack", [("Length", Distance(on.Sum(s => s.Part.Length))), ("Circuit", Distance(circuit.Length)),
                .. signals.Count > 0 ? new[] { ("Signals", string.Join(", ", signals)) } : []], width);
        }

        if (item.Kind == BoardItemKind.Label)
        {
            if (TextBox($"boardlabel{at}_{index}", item.Text, width, 48) is { } typed && typed != item.Text)
                Change(item with { Text = typed });
            var styles = Enum.GetValues<BoardLabelStyle>();
            var half = new float2((width - S(8f)) * 0.5f, 0f);
            for (var k = 0; k < styles.Length; k++)
            {
                if (k % 2 == 1)
                    ImGui.SameLine();
                var label = styles[k] switch { BoardLabelStyle.ControlPoint => "Control point", BoardLabelStyle.Milepost => "Milepost", BoardLabelStyle.Siding => "Siding", _ => "Place" };
                if (Segment($"{label}##boardstyle{k}", item.Style == styles[k], half, Accent) && item.Style != styles[k])
                    Change(item with { Style = styles[k] });
            }
        }
        else if (item.Kind == BoardItemKind.Signal)
        {
            if (ImGui.Button("Face the other way##boardflip", new float2(width, 0f)))
                Change(item with { Flip = !item.Flip });
        }

        ImGui.Dummy(new float2(0f, S(4f)));
    }

    private void DeleteBoardItems()
    {
        if (PageShown is not { } page || _boardPicked.Count == 0)
            return;
        var at = BoardPagesNow.IndexOf(page);
        var doomed = _boardPicked.Where(i => i < page.Items.Count).OrderDescending().ToList();
        ChangeBoard(p => doomed.ForEach(p[at].Items.RemoveAt));
        PickBoard(-1);
        _boardEntriesAt = double.NegativeInfinity;
    }

    // --- The page. ---

    private void DrawBoardPage()
    {
        var origin = ImGui.GetCursorScreenPos();
        var area = ImGui.GetContentRegionAvail();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + area, Rgba.Black);
        _boardArea = area;
        if (area.X < 1f || area.Y < 1f)
            return;
        ImGui.InvisibleButton("##boardpagecanvas", area, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var hovered = ImGui.IsItemHovered();
        if (PageShown is not { } page)
        {
            if (ImGui.IsItemClicked())
                WidgetSounds.Silent();
            // (Something put down with no page yet: on a new one.)
            if (_boardCarried is { } first && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                _boardCarried = null;
                var p = ImGui.GetIO().MousePos;
                if (p.X >= origin.X && p.Y >= origin.Y && p.X < origin.X + area.X && p.Y < origin.Y + area.Y)
                {
                    var items = BoardEntryItems(first, new float2(0f, 0f));
                    ChangeBoard(pages => pages.Add(new BoardPage("Page 1", items)));
                    ShowBoardPage(0);
                    _boardEntriesAt = double.NegativeInfinity;
                }
            }

            return;
        }

        RefindBoard(page);
        // (Fitted as it's first shown, and again as the window's sized, till it's been moved or zoomed.)
        var asFitted = _boardFitted.Pan.X == _boardView.Pan.X && _boardFitted.Pan.Y == _boardView.Pan.Y && _boardFitted.Zoom == _boardView.Zoom;
        var sized = _boardFitted.Area.X != area.X || _boardFitted.Area.Y != area.Y;
        if (page.Items.Count > 0 && (_boardViewOf != _boardPage || (asFitted && sized)))
        {
            _boardViewOf = _boardPage;
            FitBoard(page, area);
        }

        var mouse = ImGui.GetIO().MousePos;
        // (Over it whatever's held: something dragged here from the list keeps hold of the pointer.)
        var over = mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + area.X && mouse.Y < origin.Y + area.Y;
        var under = hovered && _boardCarried is null ? BoardCanvas.Under(page, _boardView, origin, mouse, S(10f)) : -1;
        BoardCanvas.Navigate(_boardView, origin, hovered, _boardPan);
        BoardPageInput(page, origin, hovered, over, under);

        draw.PushClipRect(origin, origin + area, true);
        BoardCanvas.Grid(draw, _boardView, origin, area);
        var track = _world.Track;
        int CircuitOf(BoardItem item)
        {
            foreach (var id in item.Segments)
                if (track.Segments.TryGetValue(id, out var s))
                    return track.CircuitOf(s).Key;
            return item.Segments.Length > 0 ? item.Segments[0] : -1;
        }

        BoardCanvas.Draw(draw, page, _boardView, origin, new BoardCanvas.Look(
            item => item.Junction < 0 || !track.Junctions.TryGetValue(item.Junction, out var j) || j.Set == item.Route ? BoardCanvas.Clear : BoardCanvas.Unlined, _ => (BoardCanvas.Occupied, false),
            i => _boardPicked.Contains(i) || i == under || (under >= 0 && under < page.Items.Count && page.Items[under] is { Junction: >= 0 } way && page.Items[i].Junction == way.Junction && page.Items[i].Route == way.Route),
            CircuitOf));
        if (_boardPicked.Count == 1 && _boardItem >= 0 && _boardItem < page.Items.Count && page.Items[_boardItem] is { Kind: BoardItemKind.Track } picked)
            foreach (var end in (ReadOnlySpan<float2>)[new float2(picked.X0, picked.Y0), new float2(picked.X1, picked.Y1)])
                draw.AddCircleFilled(BoardCanvas.ToScreen(_boardView, origin, end.X, end.Y), S(6f), Accent);
        // (What's carried, where it'd be put down.)
        var grid = BoardCanvas.ToGrid(_boardView, origin, mouse);
        if (_boardCarried is { } carried && over)
            BoardCanvas.Draw(draw, new BoardPage("", BoardEntryItems(carried, new float2(Snap(grid.X), Snap(grid.Y)))), _boardView, origin,
                new BoardCanvas.Look(_ => Accent, _ => (BoardCanvas.Occupied, false), _ => false, _ => -1));
        draw.PopClipRect();
    }

    /// The page as it was last fitted: in how big a canvas, and how that looks at it.
    private (float2 Area, float2 Pan, float Zoom) _boardFitted;

    /// The page fitted in view, all of it: its track, its signals and its labels' words.
    private void FitBoard(BoardPage page, float2 area)
    {
        BoardCanvas.Fit(page, _boardView, area);
        _boardFitted = (area, _boardView.Pan, _boardView.Zoom);
    }

    private static float Snap(float v) => MathF.Floor(v * 4f + 0.5f) / 4f;

    private void BoardPageInput(BoardPage page, float2 origin, bool hovered, bool over, int under)
    {
        var io = ImGui.GetIO();
        var grid = BoardCanvas.ToGrid(_boardView, origin, io.MousePos);
        var snapped = new float2(Snap(grid.X), Snap(grid.Y));
        var at = BoardPagesNow.IndexOf(page);

        // (Something carried: put down where it's let go over the page; let go of elsewhere at the end of a drag, or by a right-click.)
        if (_boardCarried is { } carried)
        {
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && (over || _boardCarryDragged))
            {
                _boardCarried = null;
                if (over)
                    PlaceBoardEntry(at, carried, snapped);
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                _boardCarried = null;
            return;
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            // (A handle of the one track picked first: it's stretched.)
            var drag = BoardDrag.None;
            if (_boardPicked.Count == 1 && _boardItem >= 0 && _boardItem < page.Items.Count && page.Items[_boardItem] is { Kind: BoardItemKind.Track } picked)
            {
                if (BoardCanvas.Distance(io.MousePos, BoardCanvas.ToScreen(_boardView, origin, picked.X0, picked.Y0)) < S(9f))
                    drag = BoardDrag.End0;
                else if (BoardCanvas.Distance(io.MousePos, BoardCanvas.ToScreen(_boardView, origin, picked.X1, picked.Y1)) < S(9f))
                    drag = BoardDrag.End1;
            }

            if (drag == BoardDrag.None && under < 0)
            {
                WidgetSounds.Silent();
                _boardPan = true;
                if (!io.KeyShift)
                    PickBoard(-1);
            }
            else if (drag == BoardDrag.None && io.KeyShift)
            {
                if (!_boardPicked.Remove(under))
                    _boardPicked.Add(under);
                _boardItem = _boardPicked.Count > 0 ? _boardPicked.Last() : -1;
            }
            else
            {
                if (drag == BoardDrag.None && !_boardPicked.Contains(under))
                    PickBoard(under);
                (_boardDrag, _boardDragFrom, _boardDragItems, _boardBefore) = (drag == BoardDrag.None ? BoardDrag.Move : drag, grid, [.. page.Items], Copy(BoardPagesNow));
            }
        }

        if (_boardDrag != BoardDrag.None)
            DragBoard(page, grid, snapped, under, !io.KeyAlt);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _boardPan = false;
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows) && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete))
            DeleteBoardItems();
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _boardLabelAt = snapped;
            if (under < 0 || !_boardPicked.Contains(under))
                PickBoard(under);
            ImGui.OpenPopup("##boardpagemenu");
        }

        if (!ImGui.BeginPopup("##boardpagemenu"))
            return;
        if (_boardPicked.Count == 0)
        {
            if (ImGui.MenuItem("Add label"))
            {
                ChangeBoard(p => p[at].Items.Add(new BoardItem { Kind = BoardItemKind.Label, X0 = _boardLabelAt.X, Y0 = _boardLabelAt.Y, Text = "LABEL", Style = BoardLabelStyle.Place }));
                PickBoard(BoardPagesNow[at].Items.Count - 1);
            }
        }
        else
        {
            if (_boardPicked.Count == 1 && _boardItem >= 0 && _boardItem < page.Items.Count && page.Items[_boardItem] is { Kind: BoardItemKind.Signal } signal)
            {
                var index = _boardItem;
                if (ImGui.MenuItem("Face the other way"))
                    ChangeBoard(p => p[at].Items[index] = signal with { Flip = !signal.Flip });
            }

            if (ImGui.MenuItem("Delete"))
                DeleteBoardItems();
        }

        ImGui.EndPopup();
    }

    /// What's picked dragged (or an end of it), the ends of other track joined to it following; let go, a step to undo.
    private void DragBoard(BoardPage page, float2 grid, float2 snapped, int under, bool joined)
    {
        if (page.Items.Count != _boardDragItems.Count)
        {
            _boardDrag = BoardDrag.None;
            return;
        }

        var d = new float2(Snap(grid.X - _boardDragFrom.X), Snap(grid.Y - _boardDragFrom.Y));
        var still = d.X == 0f && d.Y == 0f;
        static bool On(float x, float y, BoardItem track) =>
            BoardCanvas.DistanceTo(new float2(x, y), new float2(track.X0, track.Y0), new float2(track.X1, track.Y1)) < 0.02f;
        for (var i = 0; i < page.Items.Count; i++)
        {
            var was = _boardDragItems[i];
            var now = was;
            if (!still && _boardDrag == BoardDrag.Move)
            {
                if (_boardPicked.Contains(i))
                    now = was with { X0 = was.X0 + d.X, Y0 = was.Y0 + d.Y, X1 = was.X1 + d.X, Y1 = was.Y1 + d.Y };
                else if (joined && was.Kind == BoardItemKind.Track)
                {
                    var tracks = _boardPicked.Where(k => k < _boardDragItems.Count).Select(k => _boardDragItems[k]).Where(t => t.Kind == BoardItemKind.Track);
                    if (tracks.Any(t => On(was.X0, was.Y0, t)))
                        now = now with { X0 = was.X0 + d.X, Y0 = was.Y0 + d.Y };
                    if (tracks.Any(t => On(was.X1, was.Y1, t)))
                        now = now with { X1 = was.X1 + d.X, Y1 = was.Y1 + d.Y };
                }
            }
            else if (!still && _boardItem >= 0 && _boardItem < _boardDragItems.Count)
            {
                var held = _boardDragItems[_boardItem];
                var end = _boardDrag == BoardDrag.End0 ? new float2(held.X0, held.Y0) : new float2(held.X1, held.Y1);
                bool Here(float x, float y) => Math.Abs(x - end.X) < 0.02f && Math.Abs(y - end.Y) < 0.02f;
                if (was.Kind == BoardItemKind.Track && (i == _boardItem || joined))
                {
                    if (i == _boardItem ? _boardDrag == BoardDrag.End0 : Here(was.X0, was.Y0))
                        now = now with { X0 = snapped.X, Y0 = snapped.Y };
                    if (i == _boardItem ? _boardDrag == BoardDrag.End1 : Here(was.X1, was.Y1))
                        now = now with { X1 = snapped.X, Y1 = snapped.Y };
                }
            }

            page.Items[i] = now;
        }

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        var moved = _boardDrag == BoardDrag.Move;
        _boardDrag = BoardDrag.None;
        if (!page.Items.SequenceEqual(_boardDragItems))
            ChangeBoard(_ => { }, _boardBefore);
        else if (moved && under >= 0)
            PickBoard(under);
    }

    private float2 _boardLabelAt;

    /// The page the view was last fitted to (its place in the list).
    private int _boardViewOf = -1;

    /// Something from the list put on a page at a grid point: a circuit, a bar three squares long; a signal, its mast there; a switch,
    /// its straight way along and its leg up at 45° (a wye's sides up and down).
    private List<BoardItem> BoardEntryItems(BoardEntry entry, float2 p)
    {
        var track = _world.Track;
        (double X, double Z)[] Middles(IEnumerable<int> ids) =>
            [.. ids.Select(id => track.Segments.TryGetValue(id, out var s) ? BoardPages.MiddleOf(s) : entry.At)];
        var items = new List<BoardItem>();
        switch (entry.Kind)
        {
            case BoardEntryKind.Circuit:
                items.Add(new BoardItem { Kind = BoardItemKind.Track, X0 = p.X, Y0 = p.Y, X1 = p.X + 3f, Y1 = p.Y, Segments = entry.Segments, Middles = Middles(entry.Segments) });
                break;
            case BoardEntryKind.Signal:
                items.Add(new BoardItem { Kind = BoardItemKind.Signal, X0 = p.X, Y0 = p.Y, Signal = entry.Id, Middles = [entry.At] });
                break;
            case BoardEntryKind.Switch:
                if (!track.Junctions.TryGetValue(entry.Id, out var junction))
                    break;
                foreach (var id in junction.Points)
                {
                    if (!track.Nodes.TryGetValue(id, out var points) || BoardLayout.WaysOf(junction, points, points.Segments) is not { Count: > 0 } ways)
                        continue;
                    foreach (var (segment, route) in ways)
                    {
                        var (x1, y1) = junction.Kind == JunctionKind.Wye ? (p.X + 1f, route == 0 ? p.Y - 1f : p.Y + 1f) : route == 1 ? (p.X + 1f, p.Y - 1f) : (p.X + 2f, p.Y);
                        items.Add(new BoardItem
                        {
                            Kind = BoardItemKind.Track, X0 = p.X, Y0 = p.Y, X1 = x1, Y1 = y1, Segments = [segment], Middles = Middles([segment]), Junction = junction.Id, Route = route,
                        });
                    }

                    break;
                }

                break;
        }

        return items;
    }

    private void PlaceBoardEntry(int page, BoardEntry entry, float2 p)
    {
        var items = BoardEntryItems(entry, p);
        if (items.Count == 0)
            return;
        ChangeBoard(pages => pages[page].Items.AddRange(items));
        PickBoard(BoardPagesNow[page].Items.Count - 1);
        for (var k = 2; k <= items.Count; k++)
            _boardPicked.Add(BoardPagesNow[page].Items.Count - k);
        _boardEntriesAt = double.NegativeInfinity;
    }

    /// Items whose track's been split, joined or laid again found again (BoardPages.Refound), those whose track's gone dropped: where the
    /// track's read in. Saved, not a step to undo (it follows the track's own change, undone with it).
    private void RefindBoard(BoardPage page)
    {
        var changed = false;
        for (var i = page.Items.Count - 1; i >= 0; i--)
        {
            var item = page.Items[i];
            var found = BoardPages.Refound(item, _world.Track);
            if (ReferenceEquals(found, item))
                continue;
            changed = true;
            if (found is null)
            {
                page.Items.RemoveAt(i);
                PickBoard(-1);
            }
            else
                page.Items[i] = found;
        }

        if (changed)
            BoardPages.Save(_world.Track.RouteFolder, BoardPagesNow);
    }

    // --- In the world. ---

    /// Once a frame in 3D with the Board tool: track clicked in the world picks its item (on the page shown, else the first page with it).
    private void BoardInput(bool over)
    {
        if (_tool != Tool.Board || !over || _fly.Looking || _world.Terrain is not { } terrain || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        var (min, max) = _viewport;
        var io = ImGui.GetIO();
        var signal = SignalUnderPointer(io.MousePos, terrain.Source, min, max - min);
        var segment = signal is null ? SegmentUnderPointer(io.MousePos, terrain.Source, min, max - min) : null;
        if (signal is null && segment is null)
            return;
        var circuit = segment is not null ? _world.Track.CircuitOf(segment).Segments.Select(s => s.Id).ToHashSet() : [];
        bool Has(BoardItem item) => signal is not null ? item.Kind == BoardItemKind.Signal && item.Signal == signal.Id : item.Segments.Any(circuit.Contains);
        var pages = BoardPagesNow;
        var order = Enumerable.Range(0, pages.Count).OrderBy(k => k == _boardPage ? 0 : 1);
        foreach (var k in order)
        {
            var index = pages[k].Items.FindIndex(i => Has(i) && (segment is null || i.Segments.Contains(segment.Id)));
            if (index < 0)
                index = pages[k].Items.FindIndex(Has);
            if (index < 0)
                continue;
            (_boardPage, _boardViewOf) = (k, k);
            PickBoard(index);
            var item = pages[k].Items[index];
            _boardView.Pan = new float2(item.X0 - 8f, item.Y0 - 4f);
            return;
        }
    }

    /// The circuits on screen (on a page white, on none in the accent); what's hovered in the list, or picked on the page, lit thick.
    private void DrawBoardWorld(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var track = _world.Track;
        var placed = BoardPagesNow.SelectMany(p => p.Items).SelectMany(i => i.Segments).ToHashSet();
        var placedCircuits = new HashSet<int>();
        foreach (var id in placed)
            if (track.Segments.TryGetValue(id, out var s))
                placedCircuits.Add(track.CircuitOf(s).Key);
        var lit = new HashSet<int>();
        var litSignal = -1;
        if (_boardHoverEntry is { } entry)
        {
            if (entry.Kind == BoardEntryKind.Signal)
                litSignal = entry.Id;
            lit.UnionWith(entry.Segments);
        }
        else if (PageShown is { } page && _boardItem >= 0 && _boardItem < page.Items.Count)
        {
            var item = page.Items[_boardItem];
            if (item.Kind == BoardItemKind.Signal)
                litSignal = item.Signal;
            foreach (var id in item.Segments)
                if (track.Segments.TryGetValue(id, out var s))
                    lit.UnionWith(item.Junction >= 0 ? [id] : track.CircuitOf(s).Segments.Select(c => c.Id));
        }

        foreach (var segment in _visibleSegments)
        {
            if (BoardLayout.IsOff(segment))
                continue;
            var on = placedCircuits.Contains(track.CircuitOf(segment).Key);
            DrawPart(draw, source, segment.Part, origin, size, lit.Contains(segment.Id) ? Rgba.White : on ? Rgba.White.WithAlpha(0.55f) : Accent.WithAlpha(0.55f),
                S(lit.Contains(segment.Id) ? 6f : 3f));
        }

        foreach (var signal in _visibleSignals)
            if (signal.Kind == SignalKind.Controlled && track.MastOf(signal) is { } mast &&
                Project(Lifted(source, mast.At, FootLift(mast.OnBridge) + (mast.OnBridge ? 0.0 : 0.3)), origin, size) is { } foot)
                RingDot(draw, foot, signal.Id == litSignal);
    }
}
