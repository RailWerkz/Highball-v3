using System.Globalization;
using System.Text;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using Brutal.Pointers;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The board's System windows, as TMDS's own look (light grey, bold, black lines between white rows): the System Summary (its trains, the
/// track and time out, track warrants issued from it and out, and what's blocked), a train's sheet, opened from its menu, and the System Logs. Shown with the board, over it.
public sealed partial class DispatchBoard
{
    private string SummaryWindow => $"SYSTEM SUMMARY###systemsummary{_id}";
    private string SheetWindow => $"Train Sheet Summary###trainsheet{_id}";
    private string LogsWindow => $"SYSTEM LOGS###systemlogs{_id}";
    private string ProfileWindow => $"User Profile###userprofile{_id}";

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// Their colours.
    private static readonly (ImGuiCol Of, uint Hex)[] Greys =
    [
        (ImGuiCol.Text, 0x000000), (ImGuiCol.TextDisabled, 0x838383), (ImGuiCol.WindowBg, 0xF0F0F0), (ImGuiCol.ChildBg, 0xF0F0F0), (ImGuiCol.PopupBg, 0xF9F9F9),
        (ImGuiCol.Border, 0xACACAC), (ImGuiCol.TitleBg, 0xF3F3F3), (ImGuiCol.TitleBgActive, 0xF3F3F3), (ImGuiCol.MenuBarBg, 0xF0F0F0),
        (ImGuiCol.FrameBg, 0xFFFFFF), (ImGuiCol.FrameBgHovered, 0xFFFFFF), (ImGuiCol.FrameBgActive, 0xFFFFFF), (ImGuiCol.CheckMark, 0x000000),
        (ImGuiCol.Button, 0xDDDDDD), (ImGuiCol.ButtonHovered, 0xBEE6FD), (ImGuiCol.ButtonActive, 0xA0CDE8),
        (ImGuiCol.Header, 0xCCE8FF), (ImGuiCol.HeaderHovered, 0xE5F3FF), (ImGuiCol.HeaderActive, 0xCCE8FF),
        (ImGuiCol.Tab, 0xE8E8E8), (ImGuiCol.TabHovered, 0xD8EAF9), (ImGuiCol.TabSelected, 0xFFFFFF), (ImGuiCol.TabSelectedOverline, 0xFFFFFF),
        (ImGuiCol.TabDimmed, 0xE8E8E8), (ImGuiCol.TabDimmedSelected, 0xFFFFFF), (ImGuiCol.Separator, 0xACACAC),
        (ImGuiCol.TableHeaderBg, 0xFAFAFA), (ImGuiCol.TableBorderStrong, 0x000000), (ImGuiCol.TableBorderLight, 0x000000),
        (ImGuiCol.TableRowBg, 0xFFFFFF), (ImGuiCol.TableRowBgAlt, 0xFFFFFF),
        (ImGuiCol.ScrollbarBg, 0xF0F0F0), (ImGuiCol.ScrollbarGrab, 0xCDCDCD), (ImGuiCol.ScrollbarGrabHovered, 0xA6A6A6), (ImGuiCol.ScrollbarGrabActive, 0x606060),
        (ImGuiCol.TextSelectedBg, 0x99CCFF), (ImGuiCol.ResizeGrip, 0xF0F0F0),
    ];

    private const int GreyVars = 8;

    private static void PushGreys(bool bold = true)
    {
        foreach (var (of, hex) in Greys)
            ImGui.PushStyleColor(of, Rgba.Hex(hex).Float4);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(8f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(3f)));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(S(4f), S(2f)));
        ImGui.PushFont(bold ? SystemBold : SystemPlain, S(14f));
    }

    private static void PopGreys()
    {
        ImGui.PopFont();
        ImGui.PopStyleVar(GreyVars);
        ImGui.PopStyleColor(Greys.Length);
    }

    /// Whether the System Summary and System Logs are open: not till they're asked for.
    private bool _summary, _logs;

    /// Whether the board was the window worked last frame.
    private bool _boardFocused;

    /// Its windows kept over the board when it's clicked on (from within its window, before its menus).
    private void KeepOver()
    {
        var focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (focused && !_boardFocused)
            foreach (var name in (string[])[SummaryWindow, LogsWindow, SheetWindow, ProfileWindow, LoginWindow, SubdivisionsWindow, ConnectWindow])
                if (ImGui.Internal.FindWindowByName(name) is var window && !window.IsNull())
                    ImGui.Internal.BringWindowToDisplayFront(window);
        _boardFocused = focused;
    }

    private void SystemWindows(float2 size, Simulation? simulation, Func<Command, string?> send)
    {
        PushGreys();
        if (_summary && simulation is not null)
            Summary(size, simulation, send);
        if (_logs)
            Logs(size);
        if (_profile is { } profile)
            Profile(size, profile);
        if (_sheet is { } sheet && simulation is not null)
            Sheet(size, sheet, simulation, send);
        LoginWindows(size, simulation, send);
        PopGreys();
    }

    // --- The board's bottom: a scroll bar along the page, then a line of what's what. ---

    private static float ScrollHeight => S(14f);
    private static float BottomHeight => ScrollHeight + S(26f);

    /// Under the diagram (as big as it's drawn).
    private unsafe void Bottom(float2 diagram, string connection, bool timed)
    {
        PushGreys(bold: false);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 0f);
        var at = ImGui.GetCursorScreenPos();
        if (!LoggedOut && _page < _pages.Count && _pages[_page].Items is { Count: > 0 } items && _views.TryGetValue(_page, out var view))
        {
            // (From a little before the page's first to a little past its last, or to what's looked at, where that's past them.)
            var unit = BoardCanvas.Unit(view);
            var across = diagram.X / unit;
            var left = Math.Min(items.Min(i => i.Kind == BoardItemKind.Track ? Math.Min(i.X0, i.X1) : i.X0) - 1f, view.Pan.X);
            var right = Math.Max(items.Max(i => i.Kind == BoardItemKind.Track ? Math.Max(i.X0, i.X1) : i.X0) + 1f, view.Pan.X + across);
            var scroll = (long)((view.Pan.X - left) * unit);
            var bar = new floatRect { Min = at, Max = at + new float2(diagram.X, ScrollHeight) };
            if (ImGui.Internal.ScrollbarEx(in bar, ImGui.GetID("##boardscroll"), ImGuiAxis.X, new Ptr<long>(&scroll), (long)diagram.X, (long)((right - left) * unit)))
                view.Pan.X = left + scroll / unit;
        }

        var now = SkyClock.Now;
        var seconds = (int)(now.SkyHour * 3600f) % 86400;
        ImGui.SetCursorScreenPos(at + new float2(S(6f), ScrollHeight + S(3f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(24f), 0f));
        Part(connection);
        if (timed)
            Part(string.Create(C, $"{now.SkyMonth:00}/{now.SkyDay:00}/{now.SkyYear} {seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}"));
        if (DispatcherName is { Length: > 0 } name)
            Part(name);
        ImGui.AlignTextToFramePadding();
        ImGui.Text("Edit User Profile");
        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsItemClicked() && _profile is null)
            _profile = new ProfileDraft();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.Text($"Version: {Versions.Build.TrimStart('v')}");
        ImGui.PopStyleVar(2);
        PopGreys();

        static void Part(string text)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Rgba.Hex(0x606060).Float4, text);
            ImGui.SameLine();
        }
    }

    /// The dispatcher's name as the board has it (Smith, John (JAS)), empty if it's not been given.
    private static string DispatcherName
    {
        get
        {
            var (first, middle, last) = (Settings.Current.DispatcherFirst, Settings.Current.DispatcherMiddle, Settings.Current.DispatcherLast);
            var name = last.Length > 0 && first.Length > 0 ? $"{last}, {first}" : last + first;
            var initials = string.Concat(new[] { first, middle, last }.Where(n => n.Length > 0).Select(n => char.ToUpperInvariant(n[0])));
            return name.Length > 0 ? $"{name} ({initials})" : "";
        }
    }

    /// The User Profile, as it's typed.
    private sealed class ProfileDraft
    {
        public readonly ImInputString First = Filled(Settings.Current.DispatcherFirst, 32), Middle = Filled(Settings.Current.DispatcherMiddle, 1),
            Last = Filled(Settings.Current.DispatcherLast, 32);
    }

    private ProfileDraft? _profile;

    private void Profile(float2 size, ProfileDraft draft)
    {
        Kept();
        ImGui.SetNextWindowPos(_at + size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new float2(S(400f), 0f));
        var open = true;
        if (ImGui.Begin(ProfileWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            Box("Name", new float2(0f, ImGui.GetFrameHeightWithSpacing() * 3f + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2f), () =>
            {
                Typed("First Name", draft.First, S(100f));
                Typed("Middle Initial", draft.Middle, S(100f));
                Typed("Last Name", draft.Last, S(100f));
            });
            var button = new float2(-1f, S(34f));
            if (ImGui.Button("Save", button))
            {
                (Settings.Current.DispatcherFirst, Settings.Current.DispatcherMiddle, Settings.Current.DispatcherLast) =
                    (draft.First.ToString().Trim(), draft.Middle.ToString().Trim(), draft.Last.ToString().Trim());
                Settings.Save();
                open = false;
            }

            if (ImGui.Button("Cancel", button))
                open = false;
        }

        ImGui.End();
        if (!open)
            _profile = null;
    }

    // --- The System Summary. ---

    private const ImGuiTableFlags Lines = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.NoSavedSettings;

    private void Summary(float2 size, Simulation simulation, Func<Command, string?> send)
    {
        Kept();
        ImGui.SetNextWindowPos(_at + new float2(size.X * 0.07f, size.Y * 0.6f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(size.X * 0.6f, size.Y * 0.32f), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin(SummaryWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.MenuBar))
        {
            open &= !CloseMenu();
            if (ImGui.BeginTabBar("##summary"))
            {
                if (ImGui.BeginTabItem("TRAINS"))
                {
                    TrainRows(simulation, send);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("AUTHORITIES"))
                {
                    AuthorityRows(simulation.Signals);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("LINEUP"))
                {
                    LineupRows(simulation);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("HELD"))
                {
                    HeldRows(simulation);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("WARRANTS"))
                {
                    WarrantRows(simulation, send);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("DEVICE BLOCKS"))
                {
                    BlockRows(simulation.Signals, send);
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }
        }

        ImGui.End();
        if (!open)
            _summary = false;
    }

    /// A window's menu bar, with only a way to close it; whether it's been clicked.
    private static bool CloseMenu()
    {
        if (!ImGui.BeginMenuBar())
            return false;
        var closed = ImGui.MenuItem("CLOSE");
        ImGui.EndMenuBar();
        return closed;
    }

    /// A table begun, over the room left: its columns, those with a share of the width, the others as wide as they need.
    private static bool BeginRows(string id, params (string Name, float Share)[] columns)
    {
        var room = ImGui.GetContentRegionAvail();
        if (room.X < 1f || room.Y < 1f || !ImGui.BeginTable(id, columns.Length, Lines, room))
            return false;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var (name, share) in columns)
            ImGui.TableSetupColumn(name, share > 0f ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed, share);
        ImGui.TableHeadersRow();
        return true;
    }

    private static void Cell(string text)
    {
        ImGui.TableNextColumn();
        ImGui.Text(text);
    }

    /// The trains, each right-clicked for its menu.
    private void TrainRows(Simulation simulation, Func<Command, string?> send)
    {
        if (!BeginRows("##trains", ("TRAIN", 1f), ("ID UNIT", 1f), ("CLEARANCE", 0f), ("LAST OS", 1f), ("LDS", 0f), ("EMTS", 0f), ("TONS", 0f), ("LENGTH", 0f),
            ("ENGINEER", 0f), ("CONDUCTOR", 0f), ("HPT", 0f), ("TBOP", 0f), ("SPD", 0f), ("KEY", 0f), ("DIR", 0f)))
            return;
        var signals = simulation.Signals;
        foreach (var train in simulation.Trains)
        {
            var (sheet, consist, os) = (signals.SheetOf(train.Id), PtcConsist.Of(train), signals.OsOf(train.Id));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Selectable($"{(train.Symbol.Length > 0 ? train.Symbol : "None")}##summarytrain{train.Id}", false, ImGuiSelectableFlags.SpanAllColumns);
            if (ImGui.BeginPopupContextItem($"##summarymenu{train.Id}", ImGuiPopupFlags.MouseButtonRight))
            {
                TrainMenu(train, simulation, send);
                ImGui.EndPopup();
            }

            Cell(IdUnit(train, sheet));
            Cell(train.LeadUnit >= 0 && train.Cars[train.LeadUnit].Def.Ptc ? signals.ClearanceOf(train.Id).ToString(C) : "");
            Cell(os.Count > 0 ? $"{os[^1].Time} ({os[^1].Location})" : "N/A");
            Cell(consist.Loaded.ToString(C));
            Cell(consist.Empty.ToString(C));
            Cell(consist.Tons.ToString(C));
            Cell(consist.Length.ToString(C));
            Cell(EngineerOf(train, sheet));
            Cell(sheet.Conductor);
            Cell(Hpt(sheet.TotalHp > 0 ? sheet.TotalHp : HpOf(train), consist.Tons));
            Cell((sheet.Tbop > 0 ? sheet.Tbop : TbopOf(consist)).ToString(C));
            Cell(Math.Round(Math.Abs(train.Speed) * Units.MphPerMetrePerSecond).ToString(C));
            Cell(sheet.KeyTrain ? "YES" : "NO");
            Cell(sheet.Direction.Length > 0 ? sheet.Direction : os.Count > 0 ? os[^1].Direction : "UNKNOWN");
        }

        ImGui.EndTable();
    }

    private static void AuthorityRows(Interlocking signals)
    {
        if (!BeginRows("##authorities", ("NUMBER", 0f), ("ISSUED TO", 1f), ("OK TIME", 0f), ("UNTIL", 0f)))
            return;
        foreach (var time in signals.TrackTimes.Values)
        {
            var (ok, until) = signals.TimeWhen.GetValueOrDefault(time.Id, ("", ""));
            ImGui.TableNextRow();
            Cell(time.Id.ToString(C));
            Cell($"{time.Name} ({time.Limits})");
            Cell(ok);
            Cell(until);
        }

        ImGui.EndTable();
    }

    /// Each block's notes as they're typed, and what they were filled from; and what each blocked circuit's called.
    private readonly Dictionary<(BlockedKind, int), (string From, ImInputString Buffer)> _notes = [];
    private readonly Dictionary<int, string> _circuitNames = [];

    private void BlockRows(Interlocking signals, Func<Command, string?> send)
    {
        if (!BeginRows("##blocks", ("ISSUED TO", 0f), ("ISSUED TIME", 0f), ("COMPONENT(S)", 1f), ("NOTES", 1f)))
            return;
        foreach (var (key, block) in signals.DeviceBlocks)
        {
            ImGui.TableNextRow();
            Cell($"PLAYER {block.Player}");
            Cell(block.Time);
            Cell(block.Kind switch
            {
                BlockedKind.Signal => $"SIGNAL {block.Id}",
                BlockedKind.Switch => $"SWITCH {block.Id}",
                _ => $"TRACK {CircuitName(block.Id).ToUpperInvariant()}",
            });
            ImGui.TableNextColumn();
            if (!_notes.TryGetValue(key, out var box) || box.From != block.Notes && box.Buffer.ToString() == box.From)
                _notes[key] = box = (block.Notes, Filled(block.Notes, Interlocking.LongestNotes));
            ImGui.SetNextItemWidth(-1f);
            ImGui.InputText($"##notes{(int)block.Kind}.{block.Id}", box.Buffer, ImGuiInputTextFlags.None, null, IntPtr.Zero);
            if (ImGui.IsItemDeactivatedAfterEdit() && box.Buffer.ToString().Trim() is var notes && notes != block.Notes)
                Send(send, new BlockNotesCommand(block.Kind, block.Id, notes), "Notes");
        }

        ImGui.EndTable();
    }

    private string CircuitName(int key)
    {
        if (_copy is not { } copy)
            return "";
        if (!_circuitNames.TryGetValue(key, out var name))
            _circuitNames[key] = name = copy.Segments.TryGetValue(key, out var on) ? LimitsOf(copy, [copy.CircuitOf(on).Key]) : "";
        return name;
    }

    private static ImInputString Filled(string text, int longest) => new(longest + 1, Encoding.UTF8.GetBytes(text));

    private static string NameOf(TrainCar car) => Ptc.NameOf(car) is { Length: > 0 } name ? name : car.Def.Name.ToUpperInvariant();

    /// The car a train's known by: the engine its sheet says, else the one it's driven from, else its first car.
    private static string IdUnit(Train train, TrainSheet sheet) =>
        sheet.Engine.Length > 0 && train.Cars.Any(c => c.IsLocomotive && NameOf(c) == sheet.Engine) ? sheet.Engine : NameOf(train.Cars[Math.Max(train.LeadUnit, 0)]);

    private static string EngineerOf(Train train, TrainSheet sheet) => sheet.Engineer.Length > 0 ? sheet.Engineer : train.Ai ? "AI CREW" : train.Driver != Train.NoDriver ? $"PLAYER {train.Driver}" : "NO CREW";

    private static int HpOf(Train train) => (int)Math.Round(train.Cars.Where(c => c.IsLocomotive).Sum(c => c.Def.Power) / 745.69987);

    private static string Hpt(int hp, int tons) => tons > 0 ? Math.Round((double)hp / tons, 1).ToString("0.#", C) : "0";

    private static int TbopOf(PtcConsist consist) => consist.Brakes > 0 ? consist.Tons / consist.Brakes : 0;

    /// The board turned to the page a train's on, it in the middle.
    private void SwitchTo(Train train)
    {
        if (_copy is not { } copy || train.Path.Legs.Count == 0 || !copy.Segments.TryGetValue(train.Path.Legs[^1].Segment.Id, out var front))
            return;
        var circuit = copy.CircuitOf(front).Key;
        foreach (var k in Enumerable.Range(0, _pages.Count).Where(Seen).OrderBy(k => k != _page))
            if (_pages[k].Items.Find(i => i.Kind == BoardItemKind.Track && CircuitOf(i) == circuit) is { } item)
            {
                _goTo = k;
                _centre = (k, new float2((item.X0 + item.X1) * 0.5f, (item.Y0 + item.Y1) * 0.5f));
                return;
            }
    }

    /// A place on a page to be put in the middle once it's shown.
    private (int Page, float2 At)? _centre;

    // --- A train's sheet. ---

    private static readonly string[] Directions = ["NONE", "NORTH", "SOUTH", "EAST", "WEST"];

    /// A train's sheet as it's being written, as it was when it was opened; and whether it's to open at its times.
    private sealed class SheetDraft(Train train, TrainSheet was, bool osTimes)
    {
        public readonly int Train = train.Id;
        public readonly PtcConsist Consist = PtcConsist.Of(train);
        public bool OsTimes = osTimes;
        public readonly ImInputString Symbol = Filled(train.Symbol, TagCommand.Longest), Hotd = Filled(was.Hotd, TrainSheet.LongestName),
            Engineer = Filled(EngineerOf(train, was), TrainSheet.LongestName), Conductor = Filled(was.Conductor, TrainSheet.LongestName),
            Comments = Filled(was.Comments, TrainSheet.LongestComments);
        public string Engine = IdUnit(train, was), Direction = was.Direction;
        public int MaxSpeed = was.MaxSpeed > 0 ? was.MaxSpeed : PtcConsist.Of(train).Speed, Tbop = was.Tbop > 0 ? was.Tbop : TbopOf(PtcConsist.Of(train)),
            TotalHp = was.TotalHp > 0 ? was.TotalHp : HpOf(train);
        public TrainPriority Priority = was.Priority;
        public bool HazMat = was.HazMat, HighWide = was.HighWide, KeyTrain = was.KeyTrain, Helper = was.Helper;

        private readonly string _engine = IdUnit(train, TrainSheet.Blank), _engineer = EngineerOf(train, TrainSheet.Blank);
        private readonly int _hp = HpOf(train);

        /// As it's written: what's as the train itself has it left to go by the train.
        public TrainSheet Written() => new()
        {
            Engine = Engine == _engine ? "" : Engine, Direction = Direction, Hotd = Hotd.ToString().Trim(),
            MaxSpeed = MaxSpeed == Consist.Speed ? 0 : MaxSpeed, Tbop = Tbop == TbopOf(Consist) ? 0 : Tbop, TotalHp = TotalHp == _hp ? 0 : TotalHp,
            Priority = Priority, HazMat = HazMat, HighWide = HighWide, KeyTrain = KeyTrain, Helper = Helper, Comments = Comments.ToString(),
            Engineer = Engineer.ToString().Trim() is var engineer && engineer == _engineer ? "" : engineer, Conductor = Conductor.ToString().Trim(),
        };
    }

    private SheetDraft? _sheet;

    private void Sheet(float2 size, SheetDraft draft, Simulation simulation, Func<Command, string?> send)
    {
        if (simulation.Trains.FirstOrDefault(t => t.Id == draft.Train) is not { } train)
        {
            _sheet = null;
            return;
        }

        Kept();
        ImGui.SetNextWindowPos(_at + size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new float2(S(700f), S(400f)), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin(SheetWindow, ref open, ImGuiWindowFlags.NoCollapse))
        {
            var room = ImGui.GetContentRegionAvail();
            room.Y -= ImGui.GetFrameHeightWithSpacing();
            if (room.X > S(40f) && room.Y > S(40f))
            {
                if (ImGui.BeginChild("##sheet", room) && ImGui.BeginTabBar("##sheettabs"))
                {
                    Tab("Train", () => TrainTab(draft, train, simulation.Railway.Lines));
                    Tab("OS Times", () => OsTab(simulation.Signals.OsOf(train.Id)), draft.OsTimes);
                    Tab("Composition", () => Box("COMPOSITION", default, () =>
                    {
                        var consist = PtcConsist.Of(train);
                        Said("LENGTH:", consist.Length.ToString(C), S(80f));
                        Said("TONS:", consist.Tons.ToString(C), S(80f));
                        Said("LOADS:", consist.Loaded.ToString(C), S(80f));
                        Said("EMPTIES:", consist.Empty.ToString(C), S(80f));
                    }));
                    Tab("Comments", () => Box("COMMENTS", default, () =>
                    {
                        if (ImGui.GetContentRegionAvail() is { X: >= 1f, Y: >= 1f } all)
                            ImGui.InputTextMultiline("##comments", draft.Comments, all, ImGuiInputTextFlags.None, null, IntPtr.Zero);
                    }));
                    Tab("Crew", () => Box("CREW", default, () =>
                    {
                        Typed("ENGINEER:", draft.Engineer, S(90f));
                        Typed("CONDUCTOR:", draft.Conductor, S(90f));
                    }));
                    ImGui.EndTabBar();
                    draft.OsTimes = false;
                }

                ImGui.EndChild();
            }

            var button = new float2(S(100f), 0f);
            if (ImGui.Button("SAVE", button))
            {
                Send(send, new TrainSheetCommand(train.Id, draft.Symbol.ToString().Trim(), draft.Written()), "Train sheet");
                open = false;
            }

            ImGui.SameLine(Math.Max(ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - button.X, 0f));
            if (ImGui.Button("CANCEL", button))
                open = false;
        }

        ImGui.End();
        if (!open)
            _sheet = null;

        static void Tab(string name, Action draw, bool picked = false)
        {
            if (!ImGui.BeginTabItem(name, picked ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                return;
            draw();
            ImGui.EndTabItem();
        }
    }

    private static void TrainTab(SheetDraft draft, Train train, LineData lines)
    {
        var left = ImGui.GetContentRegionAvail().X * 0.5f;
        ImGui.BeginGroup();
        Box("TRAIN ID", new float2(left, ImGui.GetFrameHeightWithSpacing() * 5f + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2f), () =>
        {
            var label = S(90f);
            Typed("SYMBOL:", draft.Symbol, label);
            Pick("ENGINE ID:", draft.Engine, [.. train.Cars.Where(c => c.IsLocomotive).Select(NameOf)], label, e => draft.Engine = e);
            Pick("DIRECTION:", draft.Direction.Length > 0 ? draft.Direction : "NONE", Directions, label, d => draft.Direction = d == "NONE" ? "" : d);
            Typed("HOTD:", draft.Hotd, label);
            Said("EOT:", train.Cars[^1].DeviceAt(rear: true) switch { EndDevice.Eot => "EOT", EndDevice.Flag => "FLAG", _ => "NONE" }, label);
        });
        // (What its symbol reads as, as it's typed: by the rules of the railroad whose track it's on first; what of it couldn't be read.)
        var railroad = RuleSets.Of(train.Path.FrontLeg.Segment.RuleSet)?.Railroad;
        if (Symbols.Read(draft.Symbol.ToString(), lines, railroad) is { } reading)
        {
            var style = ImGui.GetStyle();
            var high = ImGui.GetFrameHeightWithSpacing() * 4f + ImGui.GetTextLineHeightWithSpacing() * (1 + reading.Problems.Count) + style.WindowPadding.Y * 2f;
            Box("SYMBOL", new float2(left, high), () =>
            {
                var label = S(90f);
                Said("CLASS:", reading.Class is { } cls ? $"{cls.ToUpperInvariant()} ({reading.Railroad})" : "", label);
                Said("PRIORITY:", Symbols.PriorityOf(reading, draft.Priority)?.ToString(C) ?? "", label);
                Said("FROM:", reading.From is { } from ? $"{from} {reading.FromName?.ToUpperInvariant()}".Trim() : "", label);
                Said("TO:", reading.To is { } to ? $"{to} {reading.ToName?.ToUpperInvariant()}".Trim() : "", label);
                foreach (var problem in reading.Problems)
                    ImGui.TextColored(Rgba.Hex(0xB02020).Float4, $"Not read: {problem}");
            });
        }

        Box("OTHER INFO", new float2(left, 0f), () =>
        {
            var (label, box) = (S(80f), S(110f));
            Number("MAX SPD:", ref draft.MaxSpeed, label, box);
            ImGui.SameLine();
            ImGui.Checkbox("HAZ MAT", ref draft.HazMat);
            Label("HPT:", label);
            ReadOnly("HPT:", Hpt(draft.TotalHp, draft.Consist.Tons), box);
            ImGui.SameLine();
            ImGui.Checkbox("HIGH-WIDE", ref draft.HighWide);
            Number("TBOP:", ref draft.Tbop, label, box);
            ImGui.SameLine();
            ImGui.Checkbox("KEY TRAIN", ref draft.KeyTrain);
            Number("TOTAL HP:", ref draft.TotalHp, label, box);
            ImGui.SameLine();
            ImGui.Checkbox("HELPER TRAIN", ref draft.Helper);
            Pick("PRIORITY:", draft.Priority.ToString(), Enum.GetNames<TrainPriority>(), label, p => draft.Priority = Enum.Parse<TrainPriority>(p));
        });
        ImGui.EndGroup();
        ImGui.SameLine();
        Box("OTHER UNITS", default, () =>
        {
            if (ImGui.GetContentRegionAvail() is not { X: >= 1f, Y: >= 1f } all)
                return;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Rgba.White.Float4);
            if (ImGui.BeginChild("##units", all, ImGuiChildFlags.Borders))
                foreach (var car in train.Cars.Where(c => c.IsLocomotive && NameOf(c) != draft.Engine))
                    ImGui.Text(NameOf(car));
            ImGui.EndChild();
            ImGui.PopStyleColor();
        });
    }

    private static void OsTab(IReadOnlyList<TrainOs> times)
    {
        if (!BeginRows("##os", ("OS TIME", 0f), ("OS LOCATION", 1f), ("SUBDIVISION", 1f), ("SPEED", 0f), ("DIRECTION", 0.6f)))
            return;
        foreach (var os in times)
        {
            ImGui.TableNextRow();
            Cell(os.Time);
            Cell(os.Location);
            Cell(os.Subdivision);
            Cell(os.Mph.ToString(C));
            Cell(os.Direction);
        }

        ImGui.EndTable();
    }

    /// A box with a line round it, its name at its head (no size: all that's left).
    private static void Box(string name, float2 size, Action draw)
    {
        var room = ImGui.GetContentRegionAvail();
        var over = new float2(size.X > 0f ? size.X : room.X, size.Y > 0f ? size.Y : room.Y);
        if (over.X < 1f || over.Y < 1f)
            return;
        if (ImGui.BeginChild($"##box{name}", over, ImGuiChildFlags.Borders))
        {
            ImGui.Text(name);
            draw();
        }

        ImGui.EndChild();
    }

    /// A row's name, put against the right of so wide a column, what it names after it.
    private static void Label(string name, float width)
    {
        var start = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.SetCursorPosX(start + Math.Max(width - ImGui.CalcTextSize(name).X, 0f));
        ImGui.Text(name);
        ImGui.SameLine(start + width + S(8f));
    }

    private static void Typed(string name, ImInputString into, float label)
    {
        Label(name, label);
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText($"##{name}", into, ImGuiInputTextFlags.None, null, IntPtr.Zero);
    }

    private static void Said(string name, string text, float label)
    {
        Label(name, label);
        ReadOnly(name, text, -1f);
    }

    private static void ReadOnly(string name, string text, float width)
    {
        ImGui.SetNextItemWidth(width);
        ImGui.InputText($"##{name}", Filled(text, Math.Max(text.Length, 1)), ImGuiInputTextFlags.ReadOnly, null, IntPtr.Zero);
    }

    private static void Number(string name, ref int value, float label, float width)
    {
        Label(name, label);
        ImGui.SetNextItemWidth(width);
        ImGui.InputInt($"##{name}", ref value, 1, 10, ImGuiInputTextFlags.None);
        value = Math.Max(value, 0);
    }

    private static void Pick(string name, string picked, IReadOnlyList<string> from, float label, Action<string> pick)
    {
        Label(name, label);
        ImGui.SetNextItemWidth(-1f);
        if (!ImGui.BeginCombo($"##{name}", picked))
            return;
        for (var k = 0; k < from.Count; k++)
            if (ImGui.Selectable($"{from[k]}##{k}", from[k] == picked))
                pick(from[k]);
        ImGui.EndCombo();
    }

    // --- The System Logs. ---

    /// What has happened and been refused, the newest last (followed while its end is in sight).
    private void Logs(float2 size)
    {
        Kept();
        ImGui.SetNextWindowPos(_at + new float2(size.X * 0.68f, size.Y * 0.6f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(size.X * 0.25f, size.Y * 0.32f), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin(LogsWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.MenuBar))
        {
            open &= !CloseMenu();
            var room = ImGui.GetContentRegionAvail();
            if (BeginRows("##logs", ("TIME", 0f), ("EVENT", 1f)))
            {
                // (Only the rows in sight drawn, the rest just their height.)
                var height = ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2f;
                var first = (int)(ImGui.GetScrollY() / height) - 2;
                var last = first + (int)(room.Y / height) + 4;
                var end = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 1f;
                for (var k = 0; k < _log.Count; k++)
                {
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, height);
                    if (k < first || k > last)
                        continue;
                    var (time, text, refused) = _log[k];
                    Cell(time);
                    ImGui.TableNextColumn();
                    ImGui.TextColored((refused ? Rgba.Hex(0xC00000) : Rgba.Black).Float4, text);
                }

                if (end)
                    ImGui.SetScrollHereY(1f);
                ImGui.EndTable();
            }
        }

        ImGui.End();
        if (!open)
            _logs = false;
    }
}
