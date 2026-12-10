using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F3 in a game: the dispatch board, a CTC panel like CSX's TMDS. The route's pages (BoardPages, drawn in the editor's Board tool), a
/// tab each. Lit from the interlocking (BoardCanvas draws it): each circuit white clear, green in a cleared
/// route, red occupied (the train in it named: its symbol, else its lead unit's mark and number), blue blocked; a switch's side not
/// lined grey. Each control point signal a dot, red at stop, green cleared, a yellow arrow on it fleeted.
///
/// Worked as a CTC panel is, every move a command to the host (Simulation.Apply), the same as any click in the world: a signal clicked
/// then where the train's to go (a signal at the far end, or a track) lines the route and clears it once (RouteCommand); right-click a
/// signal to fleet it, clear it once, hold it or call on; a switch's track clicked throws it; right-click a switch or a track to block
/// it or let it be. A control point out of sight has its track read in first (each command's Near tile). Dragged with the middle
/// button, or the left on nothing, to look round; the wheel zooms. The log under it tells what's happened (Interlocking.Happened) and
/// what was refused; the train sheet beside it, each train and where it is.
public sealed class DispatchBoard
{
    private bool _shown;
    private Task<(TrackNetwork Copy, List<BoardPage> Pages, List<(string, List<int>)> Regions)>? _building;
    private TrackNetwork? _copy;
    private List<BoardPage> _pages = [];
    private List<(string Heading, List<int> Pages)> _regions = [];
    private int _page;
    private readonly Dictionary<int, BoardView> _views = [];
    private Simulation? _listening;
    private int? _entrance;
    private readonly List<(string Time, string Text, bool Refused)> _log = [];
    private const int MostLog = 200;

    /// The item under the pointer on the page shown, and the one a right-click opened a menu on.
    private int _hovered = -1, _menu = -1;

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

    public void Draw(float2 size, RouteWorld world, Simulation simulation, Func<Command, string?> send)
    {
        if (!ReferenceEquals(_listening, simulation))
        {
            if (_listening is { } was)
                was.Signals.Happened -= Happened;
            simulation.Signals.Happened += Happened;
            _listening = simulation;
        }

        if (!_shown)
            return;
        if (_copy is null)
        {
            _building ??= Task.Run(() =>
            {
                var copy = new TrackNetwork(world.Track.RouteFolder, world.Regions);
                copy.Open();
                copy.ReadAll();
                var subdivisions = Subdivisions.Load(world.Track.RouteFolder);
                var pages = BoardPages.Load(world.Track.RouteFolder)
                    .Select(p => p with { Items = [.. p.Items.Select(i => BoardPages.Refound(i, copy)).OfType<BoardItem>()] }).ToList();
                var subdivisionOf = pages.Select(p => BoardPages.SubdivisionOf(p, copy)).ToList();
                return (copy, pages, BoardPages.ByDivision(subdivisionOf, subdivisions));
            });
            if (_building.IsCompletedSuccessfully)
                (_copy, _pages, _regions) = _building.Result;
        }

        ImGui.SetNextWindowPos(size * 0.05f, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(size * 0.9f, ImGuiCond.FirstUseEver);
        var open = _shown;
        if (ImGui.Begin("Dispatch board###dispatchboard", ref open, ImGuiWindowFlags.NoCollapse))
        {
            // (Each railroad's division a tab, its pages as tabs under it.)
            if (_regions.Count > 0 && ImGui.BeginTabBar("##boardregions"))
            {
                foreach (var (region, pages) in _regions)
                    if (ImGui.BeginTabItem($"{region}##boardregion{region}"))
                    {
                        if (!pages.Contains(_page))
                            (_page, _entrance) = (pages[0], null);
                        if (ImGui.BeginTabBar($"##boardpages{region}"))
                        {
                            foreach (var k in pages)
                                if (ImGui.BeginTabItem($"{_pages[k].Name}##boardpage{k}"))
                                {
                                    if (_page != k)
                                        (_page, _entrance) = (k, null);
                                    ImGui.EndTabItem();
                                }

                            ImGui.EndTabBar();
                        }

                        ImGui.EndTabItem();
                    }

                ImGui.EndTabBar();
            }

            var room = ImGui.GetContentRegionAvail();
            var sheet = S(280f);
            var logHeight = S(150f);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.Black.Float4);
            if (ImGui.BeginChild("##boarddiagram", new float2(room.X - sheet - S(8f), room.Y - logHeight - S(8f)), ImGuiChildFlags.None,
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                if (_copy is { } copy && _page < _pages.Count)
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
            ImGui.SameLine();
            if (ImGui.BeginChild("##boardsheet", new float2(sheet, room.Y - logHeight - S(8f)), ImGuiChildFlags.Borders))
                TrainSheet(simulation);
            ImGui.EndChild();
            if (ImGui.BeginChild("##boardlog", new float2(room.X, logHeight), ImGuiChildFlags.Borders))
            {
                foreach (var (time, text, refused) in _log)
                {
                    ImGui.TextColored(TextDim.Float4, time);
                    ImGui.SameLine();
                    ImGui.TextColored((refused ? Rgba.Hex(0xff5a4a) : Text).Float4, text);
                }

                if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - S(4f))
                    ImGui.SetScrollHereY(1f);
            }

            ImGui.EndChild();
        }

        ImGui.End();
        if (!open)
            Shown = false;
    }

    // --- The diagram. ---

    /// The trains' circuits (each named over the one its front's in), those the interlocking has occupied or blocked, the segments of
    /// cleared routes: lit this frame.
    private readonly Dictionary<int, string> _trains = [];
    private readonly HashSet<int> _routed = [];
    private readonly Dictionary<int, (bool Occupied, bool Blocked)> _states = [];
    private readonly Dictionary<int, int> _circuitOf = [];
    private int _routedAt = int.MinValue;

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

        _hovered = hovered ? BoardCanvas.Under(page, view, origin, ImGui.GetIO().MousePos, S(10f)) : -1;
        BoardCanvas.Navigate(view, origin, hovered, _hovered < 0);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + area, true);
        Light(copy, simulation);
        var live = simulation.Railway.Network;
        var look = new BoardCanvas.Look(
            item => Colour(item, simulation),
            item =>
            {
                var control = simulation.Signals.ControlOf(item.Signal);
                var proceeding = live.Signals.TryGetValue(item.Signal, out var signal) ? simulation.Signals.Shown(signal).Proceeding : control != SignalControl.Stop;
                return (proceeding, control == SignalControl.Fleet);
            },
            i => i == _hovered || (page.Items[i].Kind == BoardItemKind.Signal && page.Items[i].Signal == _entrance),
            CircuitOf, item => simulation.Railway.SetOf(item.Junction) == item.Route);
        BoardCanvas.Draw(draw, page, view, origin, look);

        // (Each train's name over its front's circuit: the item with its front's segment, else any of that circuit's.)
        foreach (var (circuit, name) in _trains)
        {
            if (name.Length == 0)
                continue;
            var item = page.Items.Find(i => i.Kind == BoardItemKind.Track && CircuitOf(i) == circuit);
            if (item is not null)
                BoardCanvas.Text(draw, view, origin, (item.X0 + item.X1) * 0.5f, Math.Min(item.Y0, item.Y1) - 0.42f, BoardCanvas.Tag, name);
        }

        draw.PopClipRect();
        Work(page, copy, simulation, send, hovered);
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

    private Rgba Colour(BoardItem item, Simulation simulation)
    {
        if (item.Junction >= 0 && simulation.Railway.SetOf(item.Junction) != item.Route)
            return BoardCanvas.Unlined;
        var circuit = CircuitOf(item);
        var (occupied, blocked) = StateOf(circuit, simulation);
        return _trains.ContainsKey(circuit) || (occupied && !blocked) ? BoardCanvas.Occupied
            : blocked ? BoardCanvas.Blocked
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
        foreach (var train in simulation.Trains)
        {
            foreach (var leg in train.Path.Legs)
                if (copy.Segments.TryGetValue(leg.Segment.Id, out var on))
                    _trains.TryAdd(copy.CircuitOf(on).Key, "");
            if (train.Path.Legs.Count > 0 && copy.Segments.TryGetValue(train.Path.Legs[^1].Segment.Id, out var front))
                _trains[copy.CircuitOf(front).Key] = NameOf(train);
        }

        if (_routedAt == signals.Version)
            return;
        _routedAt = signals.Version;
        _routed.Clear();
        foreach (var (id, control) in signals.Controls)
        {
            if (control == SignalControl.Stop || !live.Signals.TryGetValue(id, out var signal))
                continue;
            var at = signal;
            for (var k = 0; k < 64 && signals.RouteOf(at) is { } route; k++)
            {
                foreach (var segment in route.Path)
                    _routed.Add(segment.Id);
                if (route.Next is not { Kind: SignalKind.Automatic } next)
                    break;
                at = next;
            }
        }
    }

    /// A train as the board names it: its symbol, else its lead unit's reporting mark and road number run together (BNSF3001).
    private static string NameOf(Train train)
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

    /// The clicks: a signal then where the train's to go (a signal, or a track) clears the route once; a switch's track thrown; right-click
    /// menus to fleet, clear once, hold, call on, throw, block and let be; Escape lets go of the signal picked.
    private void Work(BoardPage page, TrackNetwork copy, Simulation simulation, Func<Command, string?> send, bool hovered)
    {
        var item = _hovered >= 0 ? page.Items[_hovered] : null;
        if (item is not null && item.Kind != BoardItemKind.Label)
            ImGui.SetTooltip(HoverText(copy, simulation, item));
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            _entrance = null;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _dragged = false;
        if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            _dragged = true;
        // (The background clicked, or the diagram dragged, makes no sound.)
        if (hovered && ((ImGui.IsMouseClicked(ImGuiMouseButton.Left) && item is null) || _dragged))
            WidgetSounds.Silent();
        if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !_dragged)
        {
            switch (item?.Kind)
            {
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
                case BoardItemKind.Track when item.Junction >= 0:
                    Send(send, new ThrowCommand(item.Junction, JunctionTile(copy, item.Junction)), $"Switch {item.Junction}");
                    break;
                default:
                    _entrance = null;
                    break;
            }
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && item is not null && item.Kind != BoardItemKind.Label)
        {
            _menu = _hovered;
            ImGui.OpenPopup("##boardmenu");
        }

        if (!ImGui.BeginPopup("##boardmenu"))
            return;
        if (_menu >= 0 && _menu < page.Items.Count && page.Items[_menu] is { } menu)
        {
            if (menu.Kind == BoardItemKind.Signal)
            {
                var near = SignalTile(copy, menu.Signal);
                foreach (var (label, control) in (ReadOnlySpan<(string, SignalControl)>)[("Fleet", SignalControl.Fleet), ("Clear once", SignalControl.Proceed),
                             ("Hold", SignalControl.Stop), ("Call on", SignalControl.CallOn)])
                    if (ImGui.MenuItem(label))
                        Send(send, new SignalCommand(menu.Signal, control, near), $"Signal {menu.Signal}: {label.ToLowerInvariant()}");
            }
            else if (menu.Kind == BoardItemKind.Track)
            {
                if (menu.Junction >= 0)
                {
                    var tile = JunctionTile(copy, menu.Junction);
                    if (ImGui.MenuItem("Throw switch"))
                        Send(send, new ThrowCommand(menu.Junction, tile), $"Switch {menu.Junction}");
                    var switchBlocked = simulation.Signals.BlockedSwitches.Contains(menu.Junction);
                    if (ImGui.MenuItem(switchBlocked ? "Let the switch be" : "Block the switch"))
                        Send(send, new BlockCommand(-1, menu.Junction, !switchBlocked, tile), $"Switch {menu.Junction}");
                }

                if (menu.Segments.Length > 0)
                {
                    var id = menu.Segments[0];
                    var tile = copy.Segments.TryGetValue(id, out var segment) ? segment.Tile : (Tile?)null;
                    var blocked = StateOf(CircuitOf(menu), simulation).Blocked;
                    if (ImGui.MenuItem(blocked ? "Let the track be" : "Block the track"))
                        Send(send, new BlockCommand(id, -1, !blocked, tile), "Track");
                }
            }
        }

        ImGui.EndPopup();
    }

    private static Tile? SignalTile(TrackNetwork copy, int signal) => copy.Signals.TryGetValue(signal, out var s) ? s.Tile : null;

    private static Tile? JunctionTile(TrackNetwork copy, int junction) => copy.Junctions.TryGetValue(junction, out var j) ? j.Tile : null;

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
                SignalControl.Fleet => "fleeted",
                SignalControl.Proceed => "cleared once",
                SignalControl.CallOn => "called on",
                _ => "held",
            };
            if (!live.Signals.TryGetValue(item.Signal, out var signal))
                return $"Signal {item.Signal}: {control}";
            var shown = simulation.Signals.Shown(signal);
            return $"Signal {item.Signal}: {shown.Aspect?.Name ?? "Stop"} ({control}){(shown.Why.Length > 0 ? $"\n{shown.Why}" : "")}";
        }

        var (occupied, blocked) = StateOf(CircuitOf(item), simulation);
        var name = item.Segments.Length > 0 && copy.Segments.TryGetValue(item.Segments[0], out var on) && on.Name is { Length: > 0 } n ? $"{n}: " : "";
        var text = $"{name}track {(blocked ? "blocked" : occupied || _trains.ContainsKey(CircuitOf(item)) ? "occupied" : "clear")}";
        if (item.Junction >= 0)
        {
            var set = simulation.Railway.SetOf(item.Junction) == 0 ? "normal" : "reverse";
            var locked = live.Junctions.TryGetValue(item.Junction, out var junction) ? simulation.Signals.Locked(junction) : null;
            text += $"\nSwitch {item.Junction}: {set}{(locked is null ? "" : $"\n{locked}")}";
        }

        return text;
    }

    // --- The log and the train sheet. ---

    private void Happened(SignalEvent e)
    {
        var text = e.Kind switch
        {
            SignalEventKind.Cleared => $"Signal {e.Id} {((SignalControl)e.Value) switch { SignalControl.Fleet => "fleeted", SignalControl.CallOn => "called on", _ => "cleared once" }}",
            SignalEventKind.Held => $"Signal {e.Id} held at stop",
            SignalEventKind.Passed => $"A train passed signal {e.Id}",
            SignalEventKind.TrafficTaken => $"Signal {e.Id} took the traffic",
            SignalEventKind.TrafficFreed => $"Signal {e.Id} let the traffic go",
            SignalEventKind.Thrown => $"Switch {e.Id} thrown {(e.Value == 0 ? "normal" : "reverse")}",
            SignalEventKind.Blocked => e.Value == 1 ? $"Switch {e.Id} blocked" : "Track blocked",
            SignalEventKind.Unblocked => e.Value == 1 ? $"Switch {e.Id} let be" : "Track let be",
            _ => "",
        };
        if (text.Length > 0)
            Log(text, false);
    }

    private void Log(string text, bool refused)
    {
        var hour = SkyClock.Now.SkyHour;
        var (h, m) = ((int)hour % 24, (int)(hour % 1f * 60f));
        _log.Add(($"{h:00}:{m:00}", text, refused));
        if (_log.Count > MostLog)
            _log.RemoveAt(0);
    }

    /// Each train: its name, where it is (the nearest control point label to its front on the page shown), and who's driving it.
    private void TrainSheet(Simulation simulation)
    {
        ImGui.TextColored(TextDim.Float4, "Trains");
        var page = _page < _pages.Count ? _pages[_page] : null;
        foreach (var train in simulation.Trains)
        {
            var where = "";
            if (page is not null && train.Path.Legs.Count > 0 && _copy is { } copy && copy.Segments.TryGetValue(train.Path.Legs[^1].Segment.Id, out var front)
                && page.Items.Find(i => i.Kind == BoardItemKind.Track && CircuitOf(i) == copy.CircuitOf(front).Key) is { } on)
                where = page.Items.Where(i => i.Kind == BoardItemKind.Label && i.Style == BoardLabelStyle.ControlPoint).MinBy(l => Math.Abs(l.X0 - on.X0))?.Text ?? "";
            ImGui.TextColored(BoardCanvas.Tag.Float4, NameOf(train));
            ImGui.SameLine();
            ImGui.TextColored(TextDim.Float4, $"{(where.Length > 0 ? $"near {where}" : "")}{(train.Driver != Train.NoDriver ? "  driven" : "")}");
        }
    }
}
