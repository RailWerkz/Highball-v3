using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F3 in a game: the dispatch board (TMDS, as it's called there), a CTC panel like CSX's, in its window's light greys. The route's pages (BoardPages, drawn in the editor's Board tool), a
/// tab each. Lit from the interlocking (BoardCanvas draws it): each circuit white clear, green in a cleared
/// route, red occupied (the train in it named: its symbol, else its lead unit's mark and number), blue blocked; a switch's side not
/// lined grey; the front end of each lined circuit pointed. Each control point signal a dot, red at stop, green cleared, a yellow wedge into it fleeted, blue blocked; its route and it salmon running time. A control
/// point in local control purple, track out on track and time orange; a slow order's speed, or a work zone's foreman, over its track.
///
/// Worked as a CTC panel is, every move a command to the host (Simulation.Apply): a signal clicked
/// then where the train's to go (a signal at the far end, or a track) lines the route and clears it once (RouteCommand); right-click a
/// signal to fleet it, clear it once, hold it or call on; a way through a switch clicked lines it that way, the square where its ways join throws it (flashing while it can't be thrown again); right-click a switch or a track to block
/// it or let it be, give track and time, or make or take off a slow order or a work zone. A control point out of sight has its track read in first (each command's Near tile). Dragged with the middle
/// button, or the left on nothing, to look round; the wheel zooms. Its System Logs tell what's happened (Interlocking.Happened) and
/// what was refused; its System Summary, its trains (each a window of its own, shown and put away with its button on the menu bar). A label to another
/// subdivision (<< PLYMOUTH SUB) clicked shows its page.
///
/// Outside the game (TMDS.exe: Outside.Tmds), its first window fills the program's own, and each other (outside: 2 and up) is a window of the
/// desktop's, all working the same railroad.
public sealed partial class DispatchBoard(int outside = 0)
{
    /// Its windows' ids' end: each board's its own.
    private readonly string _id = outside == 0 ? "" : $"{outside}";

    /// Outside the game: where its window is, how big, and the desktop's window it's in.
    private float2 _at, _size;
    private ImGuiID _viewport;

    /// The camera taken to a place (outside the game: none).
    public Action<ExtraBoardPlace>? Travel { get; set; }

    /// Another window of it asked for (outside the game: none, no button for it).
    public Action? NewWindow { get; init; }

    private bool _shown;
    private Task<BoardRoute>? _building;
    private TrackNetwork? _copy;
    private List<BoardPage> _pages = [];
    private List<(string Heading, List<int> Pages)> _regions = [];
    private List<string> _subdivisionOf = [];

    /// The subdivisions whose track isn't PTC's, and what of each page shown is on them (each subdivision's, longest first).
    private HashSet<string> _notPtc = [];
    private readonly Dictionary<int, List<List<BoardItem>>> _offPtc = [];
    private int _page;

    /// The page to be shown next, its tab picked (-1 none).
    private int _goTo = -1;
    private readonly Dictionary<int, BoardView> _views = [];
    private Simulation? _listening;
    private int? _entrance;
    private readonly List<(string Time, string Text, bool Refused)> _log = [];
    private const int MostLog = 2000;

    /// The item under the pointer on the page shown, and the one a right-click opened a menu on.
    private int _hovered = -1, _menu = -1;

    /// The switch the square of which has just been clicked, -1 none.
    private int _join = -1;

    /// Whether the left button's been dragged since it went down (a look round, not a click).
    private bool _dragged;

    public void Update()
    {
        if (Bindings.Pressed("Window.Board"))
            Shown = !Shown;
    }

    /// Shown or put away (its key, or the menu bar's View menu).
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            Sfx.Toggle();
        }
    }

    /// The pages shown.
    public IReadOnlyList<BoardPage> Pages => _pages;

    /// The route it's of, read already (outside the game).
    public void Open(BoardRoute route)
    {
        (_copy, _pages, _regions, _subdivisionOf, _notPtc) = (route.Copy, route.Pages, route.Regions, route.SubdivisionOf, route.NotPtc);
        _bridges.Clear();
    }

    /// A frame of it in the game.
    public void Draw(float2 size, RouteWorld world, Simulation simulation, Func<Command, string?> send, string connection)
    {
        if (_shown && _copy is null)
        {
            _building ??= Task.Run(() =>
            {
                var copy = new TrackNetwork(world.Track.RouteFolder, world.Regions);
                copy.Open();
                copy.ReadAll();
                return BoardRoute.Of(copy);
            });
            if (_building.IsCompletedSuccessfully)
                Open(_building.Result);
        }

        Draw(size, simulation, send, connection);
    }

    /// A frame of it (no simulation: not connected to a game).
    public void Draw(float2 size, Simulation? simulation, Func<Command, string?> send, string connection)
    {
        if (!ReferenceEquals(_listening, simulation))
        {
            if (_listening is { } was)
                was.Signals.Happened -= Happened;
            if (simulation is not null)
                simulation.Signals.Happened += Happened;
            (_listening, _draft, _sheet) = (simulation, null, null);
            _notes.Clear();
            // (Nothing to see till it's logged into: asked for at once.)
            if (outside == 1 && LoggedOut)
                _loggingIn = "";
        }

        if (!_shown)
            return;
        var post = send;
        if (simulation is not null)
            send = command => Barred(command, simulation) ?? post(command);
        var flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.MenuBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (outside == 1)
        {
            PopOut.KeepNextIn();
            ImGui.SetNextWindowPos(new float2(0f, 0f));
            ImGui.SetNextWindowSize(size);
            flags |= OutsideFlags | ImGuiWindowFlags.NoBringToFrontOnFocus;
        }
        else
        {
            ImGui.SetNextWindowPos(outside == 0 ? size * 0.05f : new float2(S(40f), S(40f)) * (outside - 1), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(size * 0.9f, ImGuiCond.FirstUseEver);
            if (outside > 0)
            {
                // (A window of the desktop's as any program's is, with its own title and its own place on the taskbar.)
                PopOut.Apart();
                flags |= OutsideFlags;
            }
        }

        var open = _shown;
        // (Its top, title to tabs, as its System windows look; what's under it, and its menus, as the game's do.)
        PushGreys(bold: false);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, outside == 0 ? ImGui.GetStyle().WindowBorderSize : 0f);
        var visible = ImGui.Begin($"TMDS###dispatchboard{_id}", ref open, flags);
        if (outside > 0)
            (_at, _size, _viewport) = (ImGui.GetWindowPos(), ImGui.GetWindowSize(), ImGui.GetWindowViewport().ID);
        ImGui.PopStyleVar();
        if (visible)
        {
            KeepOver();
            Menus(simulation, send);
            Tabs();
        }

        ImGui.PopStyleVar(3);
        PopGreys();
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(12f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(10f)));
        if (visible)
            Panes(simulation, send, connection);

        ImGui.End();
        if (simulation is not null)
            TimeWindow(simulation, send);
        ImGui.PopStyleVar(3);
        SystemWindows(outside == 0 ? size : _size, simulation, send);
        if (!open)
            Shown = false;
    }

    private const ImGuiWindowFlags OutsideFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
                                                  ImGuiWindowFlags.NoSavedSettings;

    /// The next window, one of the board's own, kept with it (outside the game: in front of the desktop's window the board's in).
    private void Kept()
    {
        if (outside > 0)
            PopOut.OwnedBy(_viewport);
    }

    /// The window's menu bar: a button for each System window, showing it or putting it away (and, outside the game, for another board).
    private void Menus(Simulation? simulation, Func<Command, string?> send)
    {
        if (!ImGui.BeginMenuBar())
            return;
        if (ImGui.MenuItem("SYSTEM SUMMARY"))
            _summary = !_summary;
        if (ImGui.MenuItem("SYSTEM LOG"))
            _logs = !_logs;
        if (NewWindow is not null && ImGui.MenuItem("NEW WINDOW"))
            NewWindow();
        LoginMenus(simulation, send);
        ImGui.EndMenuBar();
    }

    /// The pages' tabs; where there's more than one railroad's division, each division's under a tab of its own.
    private void Tabs()
    {
        var regions = _regions.FindAll(r => r.Pages.Exists(Seen));
        if (regions.Count == 0)
            return;
        if (regions.Count == 1)
        {
            PageTabs(regions[0].Heading, regions[0].Pages);
            return;
        }

        if (!ImGui.BeginTabBar("##boardregions"))
            return;
        foreach (var (region, pages) in regions)
            if (ImGui.BeginTabItem($"{region}##boardregion{region}", pages.Contains(_goTo) ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                PageTabs(region, pages);
                ImGui.EndTabItem();
            }

        ImGui.EndTabBar();
    }

    private void PageTabs(string region, List<int> pages)
    {
        if (!pages.Contains(_page))
            (_page, _entrance) = (pages[0], null);
        if (!ImGui.BeginTabBar($"##boardpages{region}"))
            return;
        foreach (var k in pages)
            if (ImGui.BeginTabItem($"{_pages[k].Name}##boardpage{k}", k == _goTo ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                if (_page != k)
                    (_page, _entrance) = (k, null);
                if (k == _goTo)
                    _goTo = -1;
                ImGui.EndTabItem();
            }

        ImGui.EndTabBar();
    }

    /// The diagram, over all the window but its bottom.
    private void Panes(Simulation? simulation, Func<Command, string?> send, string connection)
    {
        var (start, room) = (ImGui.GetCursorPos(), ImGui.GetContentRegionAvail());
        room.Y -= BottomHeight;
        if (room.X < 1f || room.Y < 1f)
            return;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Black.Float4);
        if (ImGui.BeginChild("##boarddiagram", room, ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (simulation is not null && _copy is { } copy && _page < _pages.Count && !LoggedOut)
                Diagram(_pages[_page], copy, simulation, send);
            else if (ImGui.GetContentRegionAvail() is { X: >= 1f, Y: >= 1f } empty)
            {
                ImGui.InvisibleButton("##boardempty", empty);
                if (ImGui.IsItemClicked())
                    WidgetSounds.Silent();
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.SetCursorPos(start + new float2(0f, room.Y));
        Bottom(room, connection, simulation is not null);
    }

    /// The page a label leads to (<< PLYMOUTH SUB: that subdivision's), -1 none.
    private int PageOf(BoardItem item)
    {
        if (item.Kind != BoardItemKind.Label || !(item.Text.StartsWith("<<", StringComparison.Ordinal) || item.Text.EndsWith(">>", StringComparison.Ordinal)))
            return -1;
        var tag = item.Text.Trim('<', '>', ' ');
        return Enumerable.Range(0, _pages.Count).FirstOrDefault(k => k != _page && Seen(k) && (string.Equals(BoardLayout.TagOf(_subdivisionOf[k]), tag, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_pages[k].Name, tag, StringComparison.OrdinalIgnoreCase)), -1);
    }

    // --- The diagram. ---

    /// The trains' circuits (each named over the one its front's in), those the interlocking has occupied or blocked, the segments of
    /// cleared routes (and of those running time): lit this frame.
    private readonly Dictionary<int, string> _trains = [];

    /// The segments the trains are on.
    private readonly HashSet<int> _under = [];
    private readonly HashSet<int> _routed = [], _running = [];
    private readonly Dictionary<int, (bool Occupied, bool Blocked)> _states = [];
    private readonly Dictionary<int, int> _circuitOf = [];
    private int _routedAt = int.MinValue;

    /// The circuits in local control (an unlocked turnout's), and those out on track and time (which).
    private readonly HashSet<int> _local = [];
    private readonly Dictionary<int, TrackTime> _timed = [];

    /// The circuits under each of the dispatcher's orders.
    private readonly Dictionary<TrackOrder, HashSet<int>> _ordered = [];

    /// The cleared routes, each the circuits along it in order.
    private readonly List<List<int>> _routes = [];

    private void Diagram(BoardPage page, TrackNetwork copy, Simulation simulation, Func<Command, string?> send)
    {
        var origin = ImGui.GetCursorScreenPos();
        var area = ImGui.GetContentRegionAvail();
        ImGui.InvisibleButton("##boardcanvas", area, ImGuiButtonFlags.MouseButtonMiddle);
        var hovered = ImGui.IsItemHovered();
        if (!_views.TryGetValue(_page, out var view))
        {
            _views[_page] = view = new BoardView();
            if (page.Items.Count > 0)
                view.Pan = new float2(page.Items.Min(i => Math.Min(i.X0, i.Kind == BoardItemKind.Track ? i.X1 : i.X0)) - 1f,
                    page.Items.Min(i => Math.Min(i.Y0, i.Kind == BoardItemKind.Track ? i.Y1 : i.Y0)) - 2f);
        }

        if (_centre is var (to, at) && to == _page)
        {
            view.Pan = at - area / (BoardCanvas.Unit(view) * 2f);
            _centre = null;
        }

        _hovered = hovered ? BoardCanvas.Under(page, view, origin, ImGui.GetIO().MousePos, S(10f)) : -1;
        if (hovered && BoardCanvas.LabelUnder(page, view, origin, ImGui.GetIO().MousePos) is >= 0 and var label && PageOf(page.Items[label]) >= 0)
        {
            _hovered = label;
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        // (The square a switch's thrown by, looked for as it's let go of.)
        _join = hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) ? BoardCanvas.JoinUnder(page, view, origin, ImGui.GetIO().MousePos) : -1;
        BoardCanvas.Navigate(view, origin, hovered, _hovered < 0);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + area, true);
        Light(copy, simulation);
        FindOpen(copy, simulation);
        FindApart(page, simulation);
        FindAhead(page, simulation);
        var live = simulation.Railway.Network;
        var look = new BoardCanvas.Look(
            item => Colour(item, simulation),
            item =>
            {
                var control = simulation.Signals.ControlOf(item.Signal);
                var proceeding = live.Signals.TryGetValue(item.Signal, out var signal) ? simulation.Signals.Shown(signal).Proceeding : control != SignalControl.Stop;
                return (simulation.Signals.Running.ContainsKey(item.Signal) ? BoardCanvas.Running : simulation.Signals.BlockedSignals.Contains(item.Signal) ? BoardCanvas.Blocked
                    : proceeding ? BoardCanvas.Proceed : BoardCanvas.Occupied, control == SignalControl.Fleet);
            },
            _ => false,
            CircuitOf, i => _ahead.GetValueOrDefault(i, -1));
        BoardCanvas.Draw(draw, page, view, origin, look);
        DrawBridges(draw, page, copy, simulation, view, origin, hovered);
        if (_hovered >= 0)
            BoardCanvas.Hover(draw, page, view, origin, look, _hovered);
        // (The signal a route's being lined from, marked till where to is clicked.)
        if (_entrance is { } from && page.Items.FindIndex(i => i.Kind == BoardItemKind.Signal && i.Signal == from) is >= 0 and var picked && picked != _hovered)
            BoardCanvas.Hover(draw, page, view, origin, look, picked);

        // (Each train's name by its front's circuit, the longest of the track it's lit on there.)
        var names = new List<(float2, float2)>();
        static float Long(BoardItem i) => Math.Abs(i.X1 - i.X0) - Math.Abs(i.Y1 - i.Y0) * 2f;
        foreach (var (circuit, name) in _trains)
        {
            if (name.Length == 0)
                continue;
            var by = page.Items.Where(i => i.Kind == BoardItemKind.Track && CircuitOf(i) == circuit && (i.Junction < 0 || simulation.Railway.SetOf(i.Junction) == i.Route) && !_apart.Contains(i))
                .OrderByDescending(Long).ToList();
            BoardCanvas.Name(draw, page, view, origin, by, BoardCanvas.Tag, name, names);
        }

        // (Each track and time's, over the longest of its track on the page with no train's name on it.)
        foreach (var group in _timed.GroupBy(t => t.Value, t => t.Key))
        {
            var circuits = group.ToHashSet();
            var by = page.Items.Where(i => i.Kind == BoardItemKind.Track && CircuitOf(i) is var c && circuits.Contains(c) && _trains.GetValueOrDefault(c, "").Length == 0)
                .OrderByDescending(Long).ToList();
            BoardCanvas.Name(draw, page, view, origin, by, BoardCanvas.Time,
                $"TNT {group.Key.Name}{(simulation.Signals.TimeLeft(group.Key.Id) < 0.0 ? " OVERDUE" : "")}", names);
        }

        // (Each order's, over the next longest with no name on it yet.)
        var named = new HashSet<BoardItem>();
        foreach (var (order, circuits) in _ordered)
        {
            var by = page.Items.Where(i => i.Kind == BoardItemKind.Track && !named.Contains(i) && CircuitOf(i) is var c && circuits.Contains(c) && _trains.GetValueOrDefault(c, "").Length == 0 && !_timed.ContainsKey(c))
                .OrderByDescending(Long).ToList();
            if (by.Count == 0)
                continue;
            named.Add(by[0]);
            BoardCanvas.Name(draw, page, view, origin, by, BoardCanvas.Order, NameOf(order), names);
        }

        // (Track that isn't PTC's, said so on each subdivision's of it.)
        if (!_offPtc.TryGetValue(_page, out var offPtc))
            _offPtc[_page] = offPtc = _notPtc.Count == 0 ? [] : [.. page.Items.Where(i => i.Kind == BoardItemKind.Track && i.Segments.Length > 0)
                .Select(i => (Item: i, Name: copy.Segments.TryGetValue(i.Segments[0], out var s) ? s.Name ?? "" : "")).Where(i => _notPtc.Contains(i.Name))
                .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Select(i => i.Item).OrderByDescending(Long).ToList())];
        foreach (var by in offPtc)
            BoardCanvas.Name(draw, page, view, origin, by, BoardCanvas.Unlined, "NON-PTC", names);

        draw.PopClipRect();
        Work(page, copy, simulation, send, hovered);
    }

    /// The track of the page shown that's in a train's circuit but doesn't lead to where the train is, as its switches are lined (the
    /// other track through a control point): not lit for it.
    private readonly HashSet<BoardItem> _apart = new(ReferenceEqualityComparer.Instance);

    private void FindApart(BoardPage page, Simulation simulation)
    {
        _apart.Clear();
        if (_trains.Count == 0)
            return;
        foreach (var group in page.Items.Where(i => i.Kind == BoardItemKind.Track && _trains.ContainsKey(CircuitOf(i))).GroupBy(CircuitOf))
        {
            var track = group.ToList();
            if (!track.Exists(i => i.Junction >= 0))
                continue;
            // (From what a train's on, on from end to end through what's lined.)
            var lined = track.FindAll(i => i.Junction < 0 || simulation.Railway.SetOf(i.Junction) == i.Route);
            var reached = lined.FindAll(i => i.Segments.Any(_under.Contains));
            if (reached.Count == 0)
                continue;
            lined.RemoveAll(i => reached.Exists(r => ReferenceEquals(r, i)));
            for (var k = 0; k < reached.Count; k++)
                for (var n = lined.Count - 1; n >= 0; n--)
                    if (Joined(reached[k], lined[n]))
                    {
                        reached.Add(lined[n]);
                        lined.RemoveAt(n);
                    }

            _apart.UnionWith(lined);
        }

        static bool Joined(BoardItem a, BoardItem b) => Ends(a, new float2(b.X0, b.Y0)) || Ends(a, new float2(b.X1, b.Y1));
        static bool Ends(BoardItem a, float2 at) => BoardCanvas.Near(a.X0, a.Y0, at) || BoardCanvas.Near(a.X1, a.Y1, at);
    }

    /// The end of each item of the page shown that a cleared route goes on from (0 its first, 1 its other), for the interlocking as it was.
    private readonly Dictionary<int, int> _ahead = [];
    private (int Version, BoardPage? Page) _aheadAt;

    private void FindAhead(BoardPage page, Simulation simulation)
    {
        if (_aheadAt == (_routedAt, page))
            return;
        _aheadAt = (_routedAt, page);
        _ahead.Clear();
        foreach (var route in _routes)
            for (var k = 0; k < route.Count; k++)
            {
                var (before, here, after) = (k > 0 ? route[k - 1] : -1, route[k], k + 1 < route.Count ? route[k + 1] : -1);
                var lit = Enumerable.Range(0, page.Items.Count).Where(i => page.Items[i] is { Kind: BoardItemKind.Track } item && CircuitOf(item) == here &&
                    (item.Junction < 0 || simulation.Railway.SetOf(item.Junction) == item.Route) && item.Segments.Any(_routed.Contains)).ToList();
                var ends = lit.SelectMany(i => new[] { 0, 1 }.Select(e => (Item: i, End: e, At: End(page.Items[i], e)))).ToList();
                bool Meets(float2 at, Func<int, bool> circuit) => page.Items.Exists(i => i.Kind == BoardItemKind.Track && (BoardCanvas.Near(i.X0, i.Y0, at) || BoardCanvas.Near(i.X1, i.Y1, at)) && circuit(CircuitOf(i)));
                if (after >= 0)
                {
                    foreach (var (item, end, at) in ends)
                        if (Meets(at, c => c == after))
                            _ahead[item] = end;
                    continue;
                }

                // (Its last: the end away from where it comes in.)
                var come = ends.FindIndex(e => Meets(e.At, c => c == before));
                if (before < 0 || come < 0)
                    continue;
                var leaves = ends.Where(e => !BoardCanvas.Near(e.At.X, e.At.Y, ends[come].At) && !Meets(e.At, c => c == before) &&
                    (Meets(e.At, c => c != here) || !ends.Exists(o => o.Item != e.Item && BoardCanvas.Near(o.At.X, o.At.Y, e.At)))).ToList();
                if (leaves.Count > 0)
                {
                    var far = leaves.MaxBy(e => BoardCanvas.Distance(e.At, ends[come].At));
                    _ahead[far.Item] = far.End;
                }
            }

        static float2 End(BoardItem item, int end) => end == 0 ? new float2(item.X0, item.Y0) : new float2(item.X1, item.Y1);
    }

    /// A track item's circuit (by the copy's: the whole route's), -1 none.
    private int CircuitOf(BoardItem item)
    {
        if (item.Segments.Length == 0 || _copy is not { } copy)
            return -1;
        var id = item.Segments[0];
        if (_circuitOf.TryGetValue(id, out var known))
            return known;
        return _circuitOf[id] = copy.Segments.TryGetValue(id, out var segment) ? copy.CircuitOf(segment).Key : -1;
    }

    /// How long a switch just thrown shows each way, flashing (seconds).
    private const double FlashEvery = 0.5;

    private Rgba Colour(BoardItem item, Simulation simulation)
    {
        if (item.Junction >= 0)
        {
            // (Just thrown, it flashes from the way it's set to the other and back.)
            var set = simulation.Railway.SetOf(item.Junction);
            if (simulation.Signals.JustThrown.TryGetValue(item.Junction, out var left) && left > 0.0 && (int)(left / FlashEvery) % 2 != 0)
                set = 1 - set;
            if (set != item.Route)
                return BoardCanvas.Unlined;
        }

        var circuit = CircuitOf(item);
        if (_openCircuits.Contains(circuit))
            return BoardCanvas.Occupied;
        var (occupied, blocked) = StateOf(circuit, simulation);
        return (_trains.ContainsKey(circuit) ? !_apart.Contains(item) : occupied && !blocked) ? BoardCanvas.Occupied
            : _local.Contains(circuit) ? BoardCanvas.Local
            : _draft?.Circuits.Contains(circuit) ?? _timed.ContainsKey(circuit) ? BoardCanvas.Time
            : blocked ? BoardCanvas.Blocked
            : item.Segments.Any(_running.Contains) ? BoardCanvas.Running
            : item.Segments.Any(_routed.Contains) ? BoardCanvas.Routed : BoardCanvas.Clear;
    }

    /// A circuit's state as the interlocking has it (its first segment read in on the live track), or blocked by its segments' ids.
    private (bool Occupied, bool Blocked) StateOf(int circuit, Simulation simulation)
    {
        if (_states.TryGetValue(circuit, out var known))
            return known;
        var state = (false, false);
        if (_copy is { } copy && copy.Segments.TryGetValue(circuit, out var first))
        {
            var ids = copy.CircuitOf(first).Segments;
            var live = simulation.Railway.Network;
            foreach (var segment in ids)
                if (live.Segments.TryGetValue(segment.Id, out var on))
                {
                    var c = live.CircuitOf(on);
                    state = (simulation.Signals.Occupied(c), simulation.Signals.Blocked(c));
                    break;
                }

            if (!state.Item2 && simulation.Signals.BlockedSegments.Count > 0 && ids.Any(s => simulation.Signals.BlockedSegments.Contains(s.Id)))
                state.Item2 = true;
        }

        return _states[circuit] = state;
    }

    /// The trains' circuits found and named; the cleared routes' segments, on through the automatics to the next control point (worked
    /// out again when the interlocking changes).
    private void Light(TrackNetwork copy, Simulation simulation)
    {
        var signals = simulation.Signals;
        var live = simulation.Railway.Network;
        _states.Clear();
        _trains.Clear();
        _under.Clear();
        foreach (var train in simulation.Trains)
        {
            foreach (var leg in train.Path.Legs)
                _under.Add(leg.Segment.Id);
            foreach (var leg in train.Path.Legs)
                if (copy.Segments.TryGetValue(leg.Segment.Id, out var on))
                    _trains.TryAdd(copy.CircuitOf(on).Key, "");
            if (train.Path.Legs.Count > 0 && copy.Segments.TryGetValue(train.Path.Legs[^1].Segment.Id, out var front))
                _trains[copy.CircuitOf(front).Key] = NameOf(train);
        }

        if (_routedAt == signals.Version)
            return;
        _routedAt = signals.Version;
        _local.Clear();
        foreach (var id in signals.Unlocked)
            if (copy.Junctions.TryGetValue(id, out var junction))
                foreach (var leg in junction.Legs)
                    if (copy.Segments.TryGetValue(leg, out var on) && copy.CircuitOf(on) is { Dark: false } circuit)
                        _local.Add(circuit.Key);
        _timed.Clear();
        foreach (var time in signals.TrackTimes.Values)
        {
            _timeNames[time.Id] = $"{time.Name}, {time.Limits}";
            foreach (var id in time.Segments)
                if (copy.Segments.TryGetValue(id, out var on))
                    _timed[copy.CircuitOf(on).Key] = time;
        }

        _ordered.Clear();
        foreach (var order in signals.Orders.Values)
        {
            _orderNames[order.Id] = $"{NameOf(order)}, {order.Limits}";
            _ordered[order] = [.. order.Segments.Where(copy.Segments.ContainsKey).Select(s => copy.CircuitOf(copy.Segments[s]).Key)];
        }

        _routed.Clear();
        _running.Clear();
        _routes.Clear();
        foreach (var id in signals.Controls.Where(c => c.Value != SignalControl.Stop).Select(c => c.Key).Union(signals.Running.Keys))
        {
            if (!live.Signals.TryGetValue(id, out var signal))
                continue;
            var at = signal;
            var along = new List<int>();
            for (var k = 0; k < 64 && signals.RouteOf(at) is { } route; k++)
            {
                foreach (var segment in route.Path)
                {
                    _routed.Add(segment.Id);
                    if (signals.Running.ContainsKey(id))
                        _running.Add(segment.Id);
                    if (copy.Segments.TryGetValue(segment.Id, out var on) && copy.CircuitOf(on).Key is var circuit && (along.Count == 0 || along[^1] != circuit))
                        along.Add(circuit);
                }

                if (route.Next is not { Kind: SignalKind.Automatic } next)
                    break;
                at = next;
            }

            _routes.Add(along);
        }

        // (A signal put back to stop as a train went by it: what it was cleared into, on ahead of the train, till it's there.)
        foreach (var id in signals.Traffic)
        {
            if (signals.ControlOf(id) != SignalControl.Stop)
                continue;
            var held = signals.HeldBy(id).ToList();
            var last = held.FindLastIndex(c => copy.Segments.TryGetValue(c, out var on) && _trains.ContainsKey(copy.CircuitOf(on).Key));
            if (last < 0)
                continue;
            var along = new List<int>();
            foreach (var key in held.Skip(last))
                if (copy.Segments.TryGetValue(key, out var on) && copy.CircuitOf(on) is var circuit)
                {
                    along.Add(circuit.Key);
                    if (along.Count > 1)
                        _routed.UnionWith(circuit.Segments.Select(s => s.Id));
                }

            _routes.Add(along);
        }
    }

    /// A train as the board names it: its symbol, else its lead unit's reporting mark and road number run together (BNSF3001).
    public static string NameOf(Train train)
    {
        if (train.Symbol.Length > 0)
            return train.Symbol;
        var lead = train.LeadUnit >= 0 ? train.Cars[train.LeadUnit] : train.Cars[0];
        var livery = lead.LiveryIndex >= 0 && lead.LiveryIndex < lead.Def.Liveries.Count ? lead.Def.Liveries[lead.LiveryIndex] : null;
        var number = lead.RoadNumber.Length > 0 ? lead.RoadNumber : livery?.Number ?? "";
        var name = ((livery?.Mark ?? "") + number).Replace(" ", "");
        return name.Length > 0 ? name : $"Train {train.Id}";
    }

    // --- Working it. ---

    /// The clicks: a signal then where the train's to go (a signal, or a track) clears the route once; a way through a switch lines it that way, the square where its ways join throws it; right-click
    /// menus to fleet, clear once, hold, flag by, throw, block and let be; Escape lets go of the signal picked.
    private void Work(BoardPage page, TrackNetwork copy, Simulation simulation, Func<Command, string?> send, bool hovered)
    {
        var item = _hovered >= 0 ? page.Items[_hovered] : null;
        if (item is not null && item.Kind != BoardItemKind.Label)
            ImGui.SetTooltip(HoverText(copy, simulation, item));
        else if (_bridgeHovered != 0)
            ImGui.SetTooltip(BridgeText(_bridgeHovered, simulation));
        if (Travel is not null && item is not null && Bindings.Pressed("Board.FastTravel") && PlaceOf(page, item, copy) is { } place)
        {
            Travel(place);
            Shown = false;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            (_entrance, _draft) = (null, null);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _dragged = false;
        if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            _dragged = true;
        // (The background clicked, or the diagram dragged, makes no sound.)
        if (hovered && ((ImGui.IsMouseClicked(ImGuiMouseButton.Left) && item is null && _bridgeHovered == 0) || _dragged))
            WidgetSounds.Silent();
        if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !_dragged)
        {
            switch (item?.Kind)
            {
                case null or BoardItemKind.Track when _bridgeHovered != 0 && _entrance is null && _draft is null && _join < 0 && item is not { Junction: >= 0 }:
                    ClickBridge(_bridgeHovered, copy, simulation, send);
                    break;
                case BoardItemKind.Label when PageOf(item) is >= 0 and var to:
                    _goTo = to;
                    break;
                case BoardItemKind.Track when _draft is { } draft:
                    if (CircuitOf(item) is >= 0 and var picked && copy.Segments.TryGetValue(picked, out var on) && !copy.CircuitOf(on).Dark && !draft.Circuits.Remove(picked))
                        draft.Circuits.Add(picked);
                    break;
                case not null when _draft is not null:
                    break;
                case BoardItemKind.Signal when _entrance is { } from && from != item.Signal:
                    Send(send, new RouteCommand(from, item.Signal, -1, SignalControl.Proceed, SignalTile(copy, from)), $"Route from signal {from} to signal {item.Signal}");
                    _entrance = null;
                    break;
                case BoardItemKind.Signal:
                    _entrance = _entrance == item.Signal ? null : item.Signal;
                    break;
                case BoardItemKind.Track when _entrance is { } from && item.Segments.Length > 0:
                    Send(send, new RouteCommand(from, -1, item.Segments[0], SignalControl.Proceed, SignalTile(copy, from)), $"Route from signal {from}");
                    _entrance = null;
                    break;
                case BoardItemKind.Track when _join >= 0:
                    Send(send, new ThrowCommand(_join, JunctionTile(copy, _join)), $"Switch {_join}");
                    break;
                case BoardItemKind.Track when item.Junction >= 0 && simulation.Railway.SetOf(item.Junction) == item.Route:
                    break;
                case BoardItemKind.Track when item.Junction >= 0:
                    Send(send, new ThrowCommand(item.Junction, JunctionTile(copy, item.Junction)), $"Switch {item.Junction}");
                    break;
                default:
                    _entrance = null;
                    break;
            }
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && (item is not null && item.Kind != BoardItemKind.Label || _bridgeHovered != 0))
        {
            (_menu, _bridgeMenu) = (_hovered, _bridgeHovered);
            ImGui.OpenPopup("##boardmenu");
        }

        if (!ImGui.BeginPopup("##boardmenu"))
            return;
        if (_menu >= 0 && _menu < page.Items.Count && page.Items[_menu] is { Kind: not BoardItemKind.Label } menu)
        {
            if (menu.Kind == BoardItemKind.Track && (_bridgeMenu != 0 ? _bridgeMenu : BridgeOn(menu, copy)) is not 0 and var bridge)
            {
                BridgeMenu(bridge, copy, simulation, send);
                ImGui.Separator();
            }

            if (menu.Kind == BoardItemKind.Signal)
                SignalMenu(menu.Signal, SignalTile(copy, menu.Signal), simulation.Signals, send);
            else if (menu.Kind == BoardItemKind.Track)
                TrackMenu(menu, copy, simulation, send);
        }
        else if (_bridgeMenu != 0)
            BridgeMenu(_bridgeMenu, copy, simulation, send);

        ImGui.EndPopup();
    }

    /// A signal's menu, what can't be done to it as it stands greyed.
    private void SignalMenu(int id, Tile? near, Interlocking signals, Func<Command, string?> send)
    {
        var (control, blocked) = (signals.ControlOf(id), signals.BlockedSignals.Contains(id));
        var free = !blocked && !signals.Running.ContainsKey(id);
        void To(SignalControl to, string what, int trains = 0) => Send(send, new SignalCommand(id, to, near, trains), $"Signal {id}: {what}");
        if (ImGui.MenuItem("FLEET SIGNAL", "", false, free && (control != SignalControl.Fleet || signals.FleetLeft(id) > 0)))
            To(SignalControl.Fleet, "fleet");
        if (ImGui.BeginMenu("FLEET FOR # OF TRAINS", free))
        {
            for (var k = 2; k <= 10; k++)
                if (ImGui.MenuItem($"{k}"))
                    To(SignalControl.Fleet, $"fleet for {k} trains", k);
            ImGui.EndMenu();
        }

        if (ImGui.MenuItem("CLEAR ONCE", "", false, free && control != SignalControl.Proceed))
            To(SignalControl.Proceed, "clear once");
        if (ImGui.MenuItem("CONTROL SIGNAL TO STOP", "", false, control != SignalControl.Stop))
            To(SignalControl.Stop, "stop");
        if (ImGui.MenuItem("FLAG BY SIGNAL", "", false, free && control != SignalControl.CallOn))
            To(SignalControl.CallOn, "flag by");
        if (ImGui.MenuItem(blocked ? "REMOVE DEVICE BLOCK" : "DEVICE BLOCK"))
            Send(send, new BlockCommand(-1, -1, !blocked, near, id), $"Signal {id}");
    }

    /// A track's menu, then its switch's; what can't be done as it stands greyed.
    private void TrackMenu(BoardItem item, TrackNetwork copy, Simulation simulation, Func<Command, string?> send)
    {
        if (item.Segments.Length > 0)
        {
            var id = item.Segments[0];
            var tile = copy.Segments.TryGetValue(id, out var segment) ? segment.Tile : (Tile?)null;
            var blocked = StateOf(CircuitOf(item), simulation).Blocked;
            if (ImGui.MenuItem("BLOCK-CREATE", "", false, !blocked))
                Send(send, new BlockCommand(id, -1, true, tile), "Track");
            if (ImGui.MenuItem("BLOCK-REMOVE", "", false, blocked))
                Send(send, new BlockCommand(id, -1, false, tile), "Track");
            ImGui.Separator();
            var time = simulation.Signals.TrackTimeOn(id);
            if (ImGui.MenuItem("TNT-ISSUE", "", false, time is null && segment is not null && !copy.CircuitOf(segment).Dark))
                _draft = new TimeDraft { Circuits = Stretch(copy, copy.CircuitOf(segment!)), Train = simulation.Trains.FirstOrDefault(t => t.Path.Legs.Any(l =>
                    copy.Segments.TryGetValue(l.Segment.Id, out var s) && copy.CircuitOf(s).Key == CircuitOf(item)))?.Id ?? simulation.Trains.FirstOrDefault()?.Id ?? -1 };
            if (ImGui.MenuItem("TNT-REPORT-CLEAR", "", false, time is not null))
                Send(send, new TrackTimeCommand(time!.Id, time.Train, time.Name, time.Limits, [], 0.0), "Track and time");
            if (ImGui.MenuItem("TNT-MODIFY", "", false, time is not null))
                _draft = new TimeDraft { Id = time!.Id, Train = time.Train, Name = time.Name, Circuits = [.. time.Segments.Where(copy.Segments.ContainsKey).Select(s => copy.CircuitOf(copy.Segments[s]).Key)] };
            ImGui.Separator();
            foreach (var (kind, name) in OrderKinds)
            {
                var order = simulation.Signals.OrdersOn(id).FirstOrDefault(o => o.Kind == kind);
                if (ImGui.MenuItem($"{name}-CREATE", "", false, order is null && segment is not null && !copy.CircuitOf(segment).Dark))
                    _draft = new TimeDraft { Order = kind, Circuits = Stretch(copy, copy.CircuitOf(segment!)) };
                if (ImGui.MenuItem($"{name}-REMOVE", "", false, order is not null))
                    Send(send, new OrderCommand(order!.Id, kind, 0, "", "", []), name);
            }
        }

        // (The trains on it.)
        var here = simulation.Trains.Where(t => t.Path.Legs.Any(l => copy.Segments.TryGetValue(l.Segment.Id, out var s) && copy.CircuitOf(s).Key == CircuitOf(item))).ToList();
        if (here.Count > 0)
            ImGui.Separator();
        foreach (var train in here)
            if (ImGui.BeginMenu($"{NameOf(train)}##boardtrain{train.Id}"))
            {
                TrainMenu(train, simulation, send);
                ImGui.EndMenu();
            }

        if (item.Junction < 0)
            return;
        ImGui.Separator();
        var near = JunctionTile(copy, item.Junction);
        var locked = simulation.Railway.Network.Junctions.TryGetValue(item.Junction, out var junction) && simulation.Signals.Locked(junction) is not null;
        var unlocked = simulation.Signals.Unlocked.Contains(item.Junction);
        if (ImGui.MenuItem("UNLOCK TURNOUT", "", false, !unlocked && (junction is null || simulation.Signals.AtControlPoint(junction))))
            Send(send, new LocalCommand(item.Junction, true, near), $"Switch {item.Junction}");
        if (ImGui.MenuItem("LOCK TURNOUT", "", false, unlocked))
            Send(send, new LocalCommand(item.Junction, false, near), $"Switch {item.Junction}");
        if (ImGui.MenuItem("THROW SWITCH", "", false, unlocked || !locked))
            Send(send, new ThrowCommand(item.Junction, near), $"Switch {item.Junction}");
        var switchBlocked = simulation.Signals.BlockedSwitches.Contains(item.Junction);
        if (ImGui.MenuItem(switchBlocked ? "REMOVE DEVICE BLOCK" : "DEVICE BLOCK"))
            Send(send, new BlockCommand(-1, item.Junction, !switchBlocked, near), $"Switch {item.Junction}");
    }

    /// A train's menu: its sheet, what it's ordered to do, the board turned to it, and what its crew can be let do with its PTC; what
    /// can't be done greyed.
    private void TrainMenu(Train train, Simulation simulation, Func<Command, string?> send)
    {
        var signals = simulation.Signals;
        void Order(TrainOrder order) => Send(send, new TrainOrderCommand(train.Id, order), NameOf(train));
        if (ImGui.MenuItem("EDIT"))
            _sheet = new SheetDraft(train, signals.SheetOf(train.Id), osTimes: false);
        if (ImGui.MenuItem("OS TIMES"))
            _sheet = new SheetDraft(train, signals.SheetOf(train.Id), osTimes: true);
        if (ImGui.MenuItem("RELINQUISH TRAIN", "", false, train.Driver != Train.NoDriver))
            Order(TrainOrder.Relinquish);
        if (ImGui.MenuItem("STOP TRAIN"))
            Order(TrainOrder.Stop);
        var held = signals.SheetOf(train.Id).Held;
        if (ImGui.MenuItem("HOLD TRAIN", "", held))
            Order(held ? TrainOrder.Release : TrainOrder.Hold);
        if (ImGui.MenuItem("SWITCH TO LAYOUT"))
            SwitchTo(train);
        if (ImGui.MenuItem("PTC CUT OUT-AUTHORIZE", "", false, signals.MayPermit(train, PtcPermit.CutOut)))
            Send(send, new PtcPermitCommand(train.Id, PtcPermit.CutOut), NameOf(train));
        if (ImGui.MenuItem("RESTRICTED SPEED-AUTHORIZE", "", false, signals.MayPermit(train, PtcPermit.Restricted)))
            Send(send, new PtcPermitCommand(train.Id, PtcPermit.Restricted), NameOf(train));
    }

    // --- Track and time. ---

    /// Track and time being made out (Id -1), or changed: the train, the circuits picked, and how long for (minutes). Or (Order) an order
    /// being made out: what it's for, the circuits, its speed and its foreman.
    private sealed class TimeDraft
    {
        public OrderKind? Order;
        public int Mph = 25;
        public readonly Brutal.ImGuiApi.ImInputString Foreman = new(TagCommand.Longest + 1, []);
        public int Id = -1, Train = -1, Minutes = 30;
        public string Name = "";
        public HashSet<int> Circuits = [];
    }

    private TimeDraft? _draft;

    private static readonly (OrderKind, string)[] OrderKinds = [(OrderKind.Slow, "SLOW ORDER"), (OrderKind.Work, "WORK ZONE")];

    /// What each order was, for the log once it's taken off.
    private readonly Dictionary<int, string> _orderNames = [];

    private static string NameOf(TrackOrder order) => order.Kind == OrderKind.Slow ? $"{order.Mph} MPH" : $"WORK ZONE {order.Name}";

    /// The window an order's made out in: a slow order's speed, or a work zone's foreman; the track it's over picked on the diagram.
    private void OrderWindow(TimeDraft draft, OrderKind kind, TrackNetwork copy, Func<Command, string?> send)
    {
        Kept();
        ImGui.SetNextWindowPos(outside == 0 ? ImGui.GetIO().DisplaySize * 0.5f : _at + _size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        var open = true;
        if (ImGui.Begin($"{(kind == OrderKind.Slow ? "Slow order" : "Work zone")}###trackorder{_id}", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var width = S(240f);
            ImGui.SetNextItemWidth(width);
            if (kind == OrderKind.Slow)
            {
                if (ImGui.BeginCombo("Speed", $"{draft.Mph} mph"))
                {
                    for (var mph = Interlocking.LeastSlow; mph <= Interlocking.MostSlow; mph += 5)
                        if (ImGui.Selectable($"{mph} mph", mph == draft.Mph))
                            draft.Mph = mph;
                    ImGui.EndCombo();
                }
            }
            else
                ImGui.InputText("Foreman", draft.Foreman, ImGuiInputTextFlags.None, null, IntPtr.Zero);

            var limits = draft.Circuits.Count > 0 ? LimitsOf(copy, draft.Circuits) : "";
            ImGui.SetNextItemWidth(width);
            ImGui.LabelText("Limits", limits);
            var foreman = draft.Foreman.ToString().Trim().ToUpperInvariant();
            ImGui.BeginDisabled(draft.Circuits.Count == 0 || kind == OrderKind.Work && foreman.Length == 0);
            if (ImGui.Button(kind == OrderKind.Slow ? "SLOW ORDER-CREATE" : "WORK ZONE-CREATE"))
            {
                var segments = draft.Circuits.Where(copy.Segments.ContainsKey).SelectMany(k => copy.CircuitOf(copy.Segments[k]).Segments).Select(s => s.Id).Distinct().ToArray();
                var why = send(new OrderCommand(-1, kind, draft.Mph, foreman, limits, segments));
                if (why is null)
                    _draft = null;
                else
                    Log($"{(kind == OrderKind.Slow ? "Slow order" : "Work zone")}: {why}", true);
            }

            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("CANCEL"))
                _draft = null;
        }

        ImGui.End();
        if (!open)
            _draft = null;
    }
    private static readonly int[] TimesGiven = [10, 15, 30, 45, 60, 90, 120, 240];

    /// What each track and time was, for the log once it's ended.
    private readonly Dictionary<int, string> _timeNames = [];

    /// The circuits governed into by a control point's signal (its own), by the copy.
    private HashSet<int>? _controlPoints;

    private HashSet<int> ControlPoints(TrackNetwork copy) => _controlPoints ??= [.. copy.Signals.Values.Where(s => s.Kind == SignalKind.Controlled)
        .Select(copy.FacingSegment).OfType<TrackSegment>().Select(s => copy.CircuitOf(s).Key)];

    /// A circuit and those on from it either way to the control points (a control point's own: it alone).
    private HashSet<int> Stretch(TrackNetwork copy, TrackCircuit circuit)
    {
        var found = new HashSet<int> { circuit.Key };
        if (ControlPoints(copy).Contains(circuit.Key))
            return found;
        var next = new Queue<TrackCircuit>([circuit]);
        while (next.TryDequeue(out var at) && found.Count < 64)
            foreach (var segment in at.Joints.SelectMany(j => j.Segments))
                if (copy.CircuitOf(segment) is { Dark: false } on && !ControlPoints(copy).Contains(on.Key) && found.Add(on.Key))
                    next.Enqueue(on);
        return found;
    }

    /// What so many circuits are called: the control points at their ends (CP 79 to CP 40), else the track's name.
    private string LimitsOf(TrackNetwork copy, HashSet<int> circuits)
    {
        var on = circuits.Where(copy.Segments.ContainsKey).Select(k => copy.CircuitOf(copy.Segments[k])).ToList();
        var beside = on.Concat(on.SelectMany(c => c.Joints).SelectMany(j => j.Segments).Select(copy.CircuitOf)).Select(c => c.Key).Where(ControlPoints(copy).Contains).ToHashSet();
        var ends = copy.Junctions.Values.Where(j => j.Legs.Any(l => copy.Segments.TryGetValue(l, out var leg) && beside.Contains(copy.CircuitOf(leg).Key)))
            .OrderBy(j => j.Id).GroupBy(j => copy.CircuitOf(copy.Segments[j.Legs.First(copy.Segments.ContainsKey)]).Key)
            .Select(g => g.FirstOrDefault(j => j.Name is { Length: > 0 })?.Name ?? $"CP {g.First().Id}").Distinct().ToList();
        return ends.Count > 0 ? string.Join(" to ", ends) : on.SelectMany(c => c.Segments).Select(s => s.Name).FirstOrDefault(n => n is { Length: > 0 }) ?? "track";
    }

    /// How long's left, told (12:30 left), or how long it's been overdue.
    public static string Left(double seconds)
    {
        var whole = (int)Math.Ceiling(Math.Abs(seconds));
        var time = whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
        return seconds < 0.0 ? $"overdue {time}" : $"{time} left";
    }

    /// The window track and time's made out in: the train, how long; the track it's for picked on the diagram.
    private void TimeWindow(Simulation simulation, Func<Command, string?> send)
    {
        if (_draft is not { } draft || _copy is not { } copy)
            return;
        if (draft.Order is { } kind)
        {
            OrderWindow(draft, kind, copy, send);
            return;
        }

        Kept();
        ImGui.SetNextWindowPos(outside == 0 ? ImGui.GetIO().DisplaySize * 0.5f : _at + _size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        var open = true;
        if (ImGui.Begin($"Track and time###tracktime{_id}", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var width = S(240f);
            var train = simulation.Trains.FirstOrDefault(t => t.Id == draft.Train);
            ImGui.BeginDisabled(draft.Id >= 0);
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("Train", train is not null ? NameOf(train) : draft.Name))
            {
                foreach (var t in simulation.Trains)
                    if (ImGui.Selectable($"{NameOf(t)}##timetrain{t.Id}", t.Id == draft.Train))
                        draft.Train = t.Id;
                ImGui.EndCombo();
            }

            ImGui.EndDisabled();
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("Time", $"{draft.Minutes} min"))
            {
                foreach (var minutes in TimesGiven)
                    if (ImGui.Selectable($"{minutes} min", minutes == draft.Minutes))
                        draft.Minutes = minutes;
                ImGui.EndCombo();
            }

            var limits = draft.Circuits.Count > 0 ? LimitsOf(copy, draft.Circuits) : "";
            ImGui.SetNextItemWidth(width);
            ImGui.LabelText("Limits", limits);
            ImGui.BeginDisabled(draft.Circuits.Count == 0 || (draft.Id < 0 && train is null));
            if (ImGui.Button(draft.Id < 0 ? "TNT-ISSUE" : "TNT-MODIFY"))
            {
                var segments = draft.Circuits.Where(copy.Segments.ContainsKey).SelectMany(k => copy.CircuitOf(copy.Segments[k]).Segments).Select(s => s.Id).Distinct().ToArray();
                var why = send(new TrackTimeCommand(draft.Id, draft.Train, train is not null ? NameOf(train) : draft.Name, limits, segments, draft.Minutes * 60.0));
                if (why is null)
                    _draft = null;
                else
                    Log($"Track and time: {why}", true);
            }

            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("CANCEL"))
                _draft = null;
        }

        ImGui.End();
        if (!open)
            _draft = null;
    }

    private static Tile? SignalTile(TrackNetwork copy, int signal) => copy.Signals.TryGetValue(signal, out var s) ? s.Tile : null;

    private static Tile? JunctionTile(TrackNetwork copy, int junction) => copy.Junctions.TryGetValue(junction, out var j) ? j.Tile : null;

    /// Why the host wouldn't carry a command out, told after it was sent (joined).
    public void Refused(string why) => Log(why, true);

    /// Where Fast Travel goes for an item: by its signal, its switch's points (the nearest to it, of more than one), or halfway along its
    /// track, a little way back and above, looking along. None, a label's or what's gone.
    private ExtraBoardPlace? PlaceOf(BoardPage page, BoardItem item, TrackNetwork copy)
    {
        if (item.Kind == BoardItemKind.Signal)
            return copy.Signals.TryGetValue(item.Signal, out var signal) && copy.Nodes.TryGetValue(signal.Joint, out var joint) && copy.MastOf(signal) is { } mast
                ? Looking((joint.X, joint.Y, joint.Z), mast.Way) : null;
        if (item.Kind != BoardItemKind.Track)
            return null;

        var along = item.Segments.Select(id => copy.Segments.GetValueOrDefault(id)).OfType<TrackSegment>().ToList();
        // (What's marked as the switch goes to the switch: its ways, and the bit up to its points.)
        var junctionId = item.Junction >= 0 ? item.Junction : BoardCanvas.JoinsBy(page, item, CircuitOf).Select(j => j.Junction).FirstOrDefault(-1);
        if (copy.Junctions.TryGetValue(junctionId, out var junction) && copy.FacingOf(junction) is { Count: > 0 } facing)
        {
            var by = along.Count > 0 ? BoardPages.MiddleOf(along[0]) : (facing[0].Points.X, facing[0].Points.Z);
            var (points, way) = facing.MinBy(f => (f.Points.X - by.X) * (f.Points.X - by.X) + (f.Points.Z - by.Z) * (f.Points.Z - by.Z));
            return Looking((points.X, points.Y, points.Z), way);
        }

        var left = along.Sum(s => s.Part.Length) * 0.5;
        for (var k = 0; k < along.Count; k++)
        {
            var s = along[k];
            if (left > s.Part.Length && k < along.Count - 1)
            {
                left -= s.Part.Length;
                continue;
            }

            // (From whichever of its ends the track so far, or the track on, has it taken from.)
            var backwards = k > 0 ? Ends(along[k - 1], s.To) : along.Count > 1 && Ends(along[1], s.From);
            var share = s.Part.Length > 0.0 ? Math.Clamp(left / s.Part.Length, 0.0, 1.0) : 0.5;
            if (backwards)
                share = 1.0 - share;
            var at = s.Part.At(share);
            var (from, to) = (s.Part.At(Math.Max(share - 0.01, 0.0)), s.Part.At(Math.Min(share + 0.01, 1.0)));
            var (dx, dz) = (to.X - from.X, to.Z - from.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            return Looking((at.X, s.From.Y + (s.To.Y - s.From.Y) * share, at.Z), length > 1e-6 ? (dx / length, dz / length) : (0.0, -1.0));
        }

        return null;

        static bool Ends(TrackSegment segment, TrackNode node) => segment.From == node || segment.To == node;

        // (A place in the route's metres, seen from behind it as the way given goes.)
        static ExtraBoardPlace Looking((double X, double Y, double Z) at, (double X, double Z) way)
        {
            const double Back = 25.0, Above = 7.0;
            return new ExtraBoardPlace("", at.X - way.X * Back, at.Y + Above, -(at.Z - way.Z * Back), (float)(Math.Atan2(way.X, -way.Z) * 180.0 / Math.PI), -10f);
        }
    }

    /// A command sent; a refusal logged (what's done is logged as it's seen happen: Happened).
    private void Send(Func<Command, string?> send, Command command, string what)
    {
        if (send(command) is { } why)
            Log($"{what}: {why}", true);
    }

    /// What's under the pointer, told: a signal's aspect and why; a switch's route and lock; a track's circuit.
    private string HoverText(TrackNetwork copy, Simulation simulation, BoardItem item)
    {
        var live = simulation.Railway.Network;
        if (item.Kind == BoardItemKind.Signal)
        {
            var control = simulation.Signals.ControlOf(item.Signal) switch
            {
                SignalControl.Fleet => simulation.Signals.FleetLeft(item.Signal) is > 0 and var left ? $"fleeted for {left} more train{(left == 1 ? "" : "s")}" : "fleeted",
                SignalControl.Proceed => "cleared once",
                SignalControl.CallOn => "called on",
                _ => "held",
            };
            if (simulation.Signals.BlockedSignals.Contains(item.Signal))
                control += ", blocked";
            if (simulation.Signals.Running.TryGetValue(item.Signal, out var time))
                control += $" / running time for: {(int)Math.Ceiling(time) / 60:00}:{(int)Math.Ceiling(time) % 60:00}";
            if (!live.Signals.TryGetValue(item.Signal, out var signal))
                return $"Signal {item.Signal}: {control}";
            var shown = simulation.Signals.Shown(signal);
            return $"Signal {item.Signal}: {shown.Aspect?.Name ?? "Stop"} ({control}){(shown.Why.Length > 0 ? $"\n{shown.Why}" : "")}";
        }

        var (occupied, blocked) = StateOf(CircuitOf(item), simulation);
        var name = item.Segments.Length > 0 && copy.Segments.TryGetValue(item.Segments[0], out var on) && on.Name is { Length: > 0 } n ? $"{n}: " : "";
        var text = $"{name}track {(blocked ? "blocked" : occupied || _trains.ContainsKey(CircuitOf(item)) ? "occupied" : "clear")}";
        if ((_bridgeHovered != 0 ? _bridgeHovered : BridgeOn(item, copy)) is not 0 and var bridge)
            text += $"\n{BridgeText(bridge, simulation)}";
        if (_timed.TryGetValue(CircuitOf(item), out var trackTime))
            text += $"\nTrack and time, {trackTime.Name}: {Left(simulation.Signals.TimeLeft(trackTime.Id))}";
        foreach (var (order, circuits) in _ordered)
            if (circuits.Contains(CircuitOf(item)))
                text += order.Kind == OrderKind.Slow ? $"\nSlow order, {order.Mph} mph" : $"\nWork zone, {order.Name}";
        if (item.Junction >= 0)
        {
            var set = simulation.Railway.SetOf(item.Junction) == 0 ? "normal" : "reverse";
            var locked = live.Junctions.TryGetValue(item.Junction, out var junction) ? simulation.Signals.Locked(junction) : null;
            text += $"\nSwitch {item.Junction}: {set}{(locked is null ? "" : $"\n{locked}")}";
        }

        return text;
    }

    // --- The log. ---

    private void Happened(SignalEvent e)
    {
        var text = e.Kind switch
        {
            SignalEventKind.Cleared => $"Signal {e.Id} {((SignalControl)e.Value) switch { SignalControl.Fleet => _listening?.Signals.FleetLeft(e.Id) is > 0 and var trains ? $"fleeted for {trains} trains" : "fleeted", SignalControl.CallOn => "called on", _ => "cleared once" }}",
            SignalEventKind.Held => $"Signal {e.Id} held at stop",
            SignalEventKind.Passed => $"A train passed signal {e.Id}",
            SignalEventKind.TrafficTaken => $"Signal {e.Id} took the traffic",
            SignalEventKind.TrafficFreed => $"Signal {e.Id} let the traffic go",
            SignalEventKind.Thrown => $"Switch {e.Id} thrown {(e.Value == 0 ? "normal" : "reverse")}",
            SignalEventKind.Blocked => e.Value == 2 ? $"Signal {e.Id} blocked" : e.Value == 1 ? $"Switch {e.Id} blocked" : "Track blocked",
            SignalEventKind.Unblocked => e.Value == 2 ? $"Signal {e.Id} let be" : e.Value == 1 ? $"Switch {e.Id} let be" : "Track let be",
            SignalEventKind.Unlocked => $"Switch {e.Id} unlocked",
            SignalEventKind.Locked => $"Switch {e.Id} locked",
            SignalEventKind.TimeGiven => _listening?.Signals.TrackTimes.GetValueOrDefault(e.Id) is { } given ? $"Track and time out to {_timeNames[e.Id] = $"{given.Name}, {given.Limits}"}" : "",
            SignalEventKind.OrderGiven => _listening?.Signals.Orders.GetValueOrDefault(e.Id) is { } made ? $"{(made.Kind == OrderKind.Slow ? "Slow order" : "Work zone")} created: {_orderNames[e.Id] = $"{NameOf(made)}, {made.Limits}"}" : "",
            SignalEventKind.OrderEnded => $"Order removed: {_orderNames.GetValueOrDefault(e.Id)}",
            SignalEventKind.PtcPenalty => $"{TrainOf(e.Id)}: PTC penalty brake{(_listening?.Signals.Ptc.GetValueOrDefault(e.Id) is { At.Length: > 0 } braked ? $" at {braked.At}" : "")}",
            SignalEventKind.PtcPermitted => $"{TrainOf(e.Id)}: {((PtcPermit)e.Value == PtcPermit.CutOut ? "PTC cut out" : "restricted speed")} authorized",
            SignalEventKind.TimeEnded => $"Track and time reported clear: {_timeNames.GetValueOrDefault(e.Id)}",
            _ => "",
        };
        if (text.Length > 0)
            Log(text, false);
    }

    private string TrainOf(int id) => _listening?.Trains.FirstOrDefault(t => t.Id == id) is { } train ? NameOf(train) : $"Train {id}";

    private void Log(string text, bool refused)
    {
        var hour = SkyClock.Now.SkyHour;
        var (h, m) = ((int)hour % 24, (int)(hour % 1f * 60f));
        _log.Add(($"{h:00}:{m:00}", text, refused));
        if (_log.Count > MostLog)
            _log.RemoveAt(0);
    }
}

/// What a board needs of its route: its track (all of it, read), and its pages, by railroad and division.
public sealed record BoardRoute(TrackNetwork Copy, List<BoardPage> Pages, List<(string Heading, List<int> Pages)> Regions, List<string> SubdivisionOf, HashSet<string> NotPtc)
{
    public static BoardRoute Of(TrackNetwork copy)
    {
        var subdivisions = Subdivisions.Load(copy.RouteFolder);
        var pages = BoardPages.Load(copy.RouteFolder)
            .Select(p => p with { Items = [.. p.Items.Select(i => BoardPages.Refound(i, copy)).OfType<BoardItem>()] }).ToList();
        var subdivisionOf = pages.Select(p => BoardPages.SubdivisionOf(p, copy)).ToList();
        return new BoardRoute(copy, pages, BoardPages.ByDivision(subdivisionOf, subdivisions), subdivisionOf,
            subdivisions.Values.Where(s => !s.Ptc).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }
}
