using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The schedule written (World.LineData.Schedule: Operations/Schedule.xml), in the editor's Lines window (each change a step to undo) and
/// the game's lineup window (the host's): the trains on the
/// schedule by the time they're due, and the one picked written: its symbol (and what it reads as), when it's due and the days it runs,
/// where it's from and going (as its symbol reads, or set where it can't be read), where it appears (its origin, or a place part way),
/// its engines (a saved train's, or units by model and count) and its cars (a saved train's, or blocks of a kind or commodity).
public sealed class ScheduleForm
{
    private LineData _lines = new();
    private Action<Action<LineData>> _change = _ => { };

    /// The text boxes being typed in (by their ids): what each was filled from, and its text.
    private readonly Dictionary<string, (string From, ImInputString Buffer)> _textBoxes = [];

    /// A box of text filled from what's given (refilled when that changes, unless it's being typed in): what's typed (trimmed), once
    /// it's entered or clicked away from after an edit; else null.
    private string? TextBox(string id, string current, float width, int most = 64)
    {
        if (!_textBoxes.TryGetValue(id, out var box) || (box.From != current && box.Buffer.ToString() == box.From))
            _textBoxes[id] = box = (current, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(current)));
        ImGui.SetNextItemWidth(width);
        ImGui.InputText($"##{id}", box.Buffer, ImGuiInputTextFlags.AutoSelectAll, null, IntPtr.Zero);
        if (!ImGui.IsItemDeactivatedAfterEdit())
            return null;
        var typed = box.Buffer.ToString().Trim();
        _textBoxes[id] = (typed, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(typed)));
        return typed;
    }

    private int _schedulePicked;

    /// The trains saved (TrainFiles), read again every few seconds while the page is shown.
    private List<SavedTrain> _savedTrains = [];
    private long _savedTrainsRead = long.MinValue;

    private const long SavedTrainsEvery = 3000;

    private string LocationName(int id) => _lines.Locations.FirstOrDefault(l => l.Id == id) is { } l ? (l.Code.Length > 0 ? $"{l.Name} ({l.Code})" : l.Name) : "";

    private static string HourText(double hour) => LocalTime.Clock((float)hour);

    /// A time typed as hours and minutes (14:05, 1405), in hours; none if it isn't one.
    private static double? TypedHour(string text)
    {
        var digits = text.Replace(":", "").Trim();
        if (digits.Length is < 3 or > 4 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var hhmm))
            return null;
        var (h, m) = (hhmm / 100, hhmm % 100);
        return h < 24 && m < 60 ? h + m / 60.0 : null;
    }

    private void EditScheduled(int id, Func<ScheduledTrain, ScheduledTrain> edit) =>
        _change(d =>
        {
            var at = d.Schedule.FindIndex(t => t.Id == id);
            if (at >= 0)
                d.Schedule[at] = edit(d.Schedule[at]);
        });

    /// The schedule drawn and written, each change made through change (to the line data given).
    public void Draw(LineData lines, Action<Action<LineData>> change)
    {
        (_lines, _change) = (lines, change);
        var c = CultureInfo.InvariantCulture;
        if (Environment.TickCount64 - _savedTrainsRead > SavedTrainsEvery)
            (_savedTrains, _savedTrainsRead) = (TrainFiles.All(), Environment.TickCount64);
        // (The trains by the time they're due, down the left: as wide as their columns.)
        var trains = _lines.Schedule.OrderBy(t => t.Hour).ThenBy(t => t.Symbol).ToList();
        string Code(int set, string? read) => set != 0 ? _lines.Locations.FirstOrDefault(l => l.Id == set) is { } l ? (l.Code.Length > 0 ? l.Code : l.Name) : "" : read ?? "";
        string[] Cells(ScheduledTrain t)
        {
            var reading = Symbols.Read(t.Symbol, _lines);
            var (from, to) = (Code(t.From, reading?.From), Code(t.To, reading?.To));
            return
            [
                HourText(t.Hour), t.Symbol, from.Length + to.Length > 0 ? $"{from} \u2192 {to}" : "",
                t.Made is { } made ? ScheduledMade.NameOf(made.Type) : t.CarsTrain.Length > 0 ? t.CarsTrain : t.Outbound ? "Outbound" : "Blocks",
            ];
        }

        var rows = trains.Select(t => (Train: t, Cells: Cells(t))).ToList();
        string[] heads = ["Due", "Symbol", "Route", "Type"];
        var (widths, total) = FitColumns.Of(heads, rows.Select(r => r.Cells));
        var style = ImGui.GetStyle();
        // (Wider than its columns to start with; its right edge dragged to size it.)
        var listWidth = Math.Max(total, S(200f)) + style.WindowPadding.X * 2f + S(140f);
        ImGui.SetNextWindowSizeConstraints(new float2(S(200f), 0f), new float2(float.MaxValue, float.MaxValue));
        ImGui.BeginChild("##schedlist", new float2(listWidth, 0f), ImGuiChildFlags.Borders | ImGuiChildFlags.ResizeX);
        if (ImGui.Button("New train##schedulenew"))
            _change(d =>
            {
                _schedulePicked = d.NextId;
                d.Schedule.Add(new ScheduledTrain(d.NextId++, "", 12.0, RunDays.Daily, "", "", [], "", []));
            });
        ImGui.SameLine(0f, S(6f));
        var picked = _lines.Schedule.FirstOrDefault(t => t.Id == _schedulePicked);
        ImGui.BeginDisabled(picked is null);
        if (ImGui.Button("Delete##scheduledel") && picked is not null)
        {
            var gone = picked.Id;
            _change(d => d.Schedule.RemoveAll(x => x.Id == gone));
        }

        ImGui.EndDisabled();
        if (ImGui.BeginTable("##schedule", heads.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            for (var k = 0; k < heads.Length; k++)
                ImGui.TableSetupColumn(heads[k], k < heads.Length - 1 ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch, widths[k]);
            ImGui.TableHeadersRow();
            foreach (var (t, cells) in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.Selectable($"{cells[0]}##scheduled{t.Id}", t.Id == _schedulePicked, ImGuiSelectableFlags.SpanAllColumns))
                    _schedulePicked = t.Id;
                for (var k = 1; k < cells.Length; k++)
                {
                    ImGui.TableSetColumnIndex(k);
                    ImGui.TextColored(Text.Float4, cells[k]);
                }
            }

            ImGui.EndTable();
        }

        ImGui.EndChild();
        if (picked is not null)
        {
            ImGui.SameLine();
            ImGui.BeginChild($"##schedform", new float2(0f, 0f));
            ScheduledForm(picked, c);
            ImGui.EndChild();
        }
    }

    /// The picked train written: each change made as it's let go of.
    private void ScheduledForm(ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        var label = S(90f);
        void Label(string text)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, text);
            ImGui.SameLine(label);
        }

        // (Two columns: Train over Stops; its rules or blocks over Locomotives. Each panel as tall as what's in it.)
        const ImGuiChildFlags Panel = ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding;
        var left = S(500f);
        var right = S(440f);
        ImGui.BeginGroup();
        ImGui.BeginChild($"##schedtrain{id}", new float2(left, 0f), Panel);
        Section("Train");
        Label("Symbol");
        if (TextBox($"schedsymbol{id}", t.Symbol, S(160f), TagCommand.Longest) is { } symbol && symbol.ToUpperInvariant() != t.Symbol)
            EditScheduled(id, x => x with { Symbol = symbol.ToUpperInvariant() });
        var reading = Symbols.Read(t.Symbol, _lines);
        if (reading is not null)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + label);
            ImGui.TextColored(TextDim.Float4, string.Join("  ·  ", new[]
            {
                reading.Class is { } cls ? $"{cls}{(reading.Priority is { } p ? $" (priority {p})" : "")}" : null,
                reading.From is { } f ? $"from {reading.FromName ?? f}" : null,
                reading.To is { } to ? $"to {reading.ToName ?? to}" : null,
            }.Where(s => s is not null)));
        }

        Label("Due");
        if (TextBox($"schedhour{id}", HourText(t.Hour), S(70f), 8) is { } typed && TypedHour(typed) is { } hour && Math.Abs(hour - t.Hour) > 1e-9)
            EditScheduled(id, x => x with { Hour = hour });
        ImGui.SameLine(0f, S(12f));
        foreach (var days in Enum.GetValues<RunDays>())
        {
            if (Segment($"{(days == RunDays.Daily ? "Every day" : days == RunDays.Weekdays ? "Weekdays" : "Dates")}##scheddays{id}", t.Days == days, new float2(0f, 0f), Accent)
                && t.Days != days)
                EditScheduled(id, x => x with { Days = days });
            ImGui.SameLine(0f, S(4f));
        }

        if (t.Days == RunDays.Dates)
        {
            ImGui.SameLine(0f, S(8f));
            if (TextBox($"scheddates{id}", t.Dates, S(260f), 256) is { } dates && dates != t.Dates)
                EditScheduled(id, x => x with { Dates = dates });
        }
        else
            ImGui.NewLine();

        // (Where it's from and going: as its symbol reads, unless set; where it appears.)
        var places = _lines.Locations.OrderBy(l => l.Line).ThenBy(l => l.Name).ToList();
        void Place(string name, string fallback, int set, Func<ScheduledTrain, int, ScheduledTrain> with)
        {
            Label(name);
            ImGui.SetNextItemWidth(S(260f));
            if (ImGui.BeginCombo($"##sched{name}{id}", set == 0 ? fallback : LocationName(set)))
            {
                if (ImGui.Selectable($"{fallback}##sched{name}none", set == 0) && set != 0)
                    EditScheduled(id, x => with(x, 0));
                foreach (var l in places)
                    if (ImGui.Selectable($"{LocationName(l.Id)}##sched{name}{l.Id}", l.Id == set) && l.Id != set)
                        EditScheduled(id, x => with(x, l.Id));
                ImGui.EndCombo();
            }
        }

        Place("From", reading?.From is { } rf ? $"As its symbol reads: {reading.FromName ?? rf}" : "Its symbol doesn't say", t.From, (x, v) => x with { From = v });
        Place("To", reading?.To is { } rt ? $"As its symbol reads: {reading.ToName ?? rt}" : "Its symbol doesn't say", t.To, (x, v) => x with { To = v });
        Place("Appears at", "Its origin", t.Appear, (x, v) => x with { Appear = v });

        // (What it is: a generated type, its blocks, or a saved train's cars.)
        static bool Engine(CarSpec car) => VehicleLibrary.Find(car.Vehicle)?.Kind == VehicleKind.Locomotive;
        Label("Train type");
        ImGui.SetNextItemWidth(S(260f));
        var typeName = t.Made is { } made ? ScheduledMade.NameOf(made.Type) : t.CarsTrain.Length > 0 ? t.CarsTrain : "Blocks";
        if (ImGui.BeginCombo($"##schedtype{id}", typeName, ImGuiComboFlags.HeightLarge))
        {
            foreach (var type in Enum.GetValues<ScheduledType>())
                if (ImGui.Selectable($"{ScheduledMade.NameOf(type)}##schedtype{type}", t.Made?.Type == type) && t.Made?.Type != type)
                    EditScheduled(id, x => x with
                    {
                        CarsTrain = "", PowerTrain = "",
                        Made = x.Made is { } m ? m with { Type = type, Cars = [], Least = 0.0, Most = 0.0 } : new ScheduledMade(type, [], true, true, "", true, false),
                    });
            ImGui.Separator();
            if (ImGui.Selectable($"Blocks##schedtypeblocks", t.Made is null && t.CarsTrain.Length == 0) && (t.Made is not null || t.CarsTrain.Length > 0))
                EditScheduled(id, x => x with { CarsTrain = "", Made = null });
            foreach (var saved in _savedTrains.Where(st => st.Cars.Any(car => !Engine(car))))
                if (ImGui.Selectable($"{saved.Name}##schedtypesaved{saved.Name}", t.Made is null && saved.Name == t.CarsTrain) && (t.Made is not null || saved.Name != t.CarsTrain))
                    EditScheduled(id, x => x with { CarsTrain = saved.Name, Made = null });
            ImGui.EndCombo();
        }

        ImGui.EndChild();
        ImGui.BeginChild($"##schedstops{id}", new float2(left, 0f), Panel);
        Section("Stops");
        StopRows(t, c, places);
        ImGui.EndChild();
        ImGui.EndGroup();

        // (Its rules: a generated train's, or its blocks.)
        ImGui.SameLine();
        ImGui.BeginGroup();
        if (t.Made is not null || t.CarsTrain.Length == 0)
        {
            ImGui.BeginChild($"##schedrules{id}", new float2(right, 0f), Panel);
            if (t.Made is { } rules)
                RulesPanel(t, rules);
            else
            {
                Section("Blocks");
                BlockRows(t, c);
            }

            ImGui.EndChild();
        }

        // (Its locomotives: a generated train's types, as many as it needs; else its units by model, or a saved train's.)
        ImGui.BeginChild($"##schedlocos{id}", new float2(right, 0f), Panel);
        Section("Locomotives");
        void Saved(string name, string set, Func<SavedTrain, bool> fits, string own, Func<ScheduledTrain, string, ScheduledTrain> with)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, name);
            ImGui.SameLine(S(70f));
            ImGui.SetNextItemWidth(S(230f));
            if (ImGui.BeginCombo($"##sched{name}{id}", set.Length == 0 ? own : set))
            {
                if (ImGui.Selectable($"{own}##sched{name}own", set.Length == 0) && set.Length > 0)
                    EditScheduled(id, x => with(x, ""));
                foreach (var saved in _savedTrains.Where(fits))
                    if (ImGui.Selectable($"{saved.Name}##sched{name}{saved.Name}", saved.Name == set) && saved.Name != set)
                        EditScheduled(id, x => with(x, saved.Name));
                ImGui.EndCombo();
            }
        }

        if (t.Made is not null)
            LocoTypes(t);
        else
        {
            Saved("Engines", t.PowerTrain, st => st.Cars.Any(Engine), "Units by model", (x, v) => x with { PowerTrain = v });
            if (t.PowerTrain.Length == 0)
                UnitsRows(t, c);
        }

        ImGui.EndChild();
        ImGui.EndGroup();
    }

    /// Its stops, in order: each one's place, its work, how long it stands there (minutes), and the helpers it puts on.
    private void StopRows(ScheduledTrain t, CultureInfo c, List<LineLocation> places)
    {
        var id = t.Id;
        var models = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Locomotive).OrderBy(v => v.Name).ToList();
        var stops = t.Stopping;
        for (var k = 0; k < stops.Length; k++)
        {
            var (s, at) = (stops[k], k);
            ScheduledTrain With(ScheduledTrain x, ScheduledStop now) => x with { Stops = [.. x.Stopping.Select((v, i) => i == at ? now : v)] };
            ImGui.SetNextItemWidth(S(230f));
            if (ImGui.BeginCombo($"##schedstop{id}.{k}", LocationName(s.Place)))
            {
                foreach (var l in places.Where(l => l.Kind != LocationKind.Beyond))
                    if (ImGui.Selectable($"{LocationName(l.Id)}##schedstopplace{l.Id}", l.Id == s.Place) && l.Id != s.Place)
                        _change(d => Edit(d, id, x => With(x, s with { Place = l.Id })));
                ImGui.EndCombo();
            }

            static string WorkName(StopWork work) => work switch
            {
                StopWork.CrewChange => "Crew change", StopWork.AddHelpers => "Add helpers", StopWork.CutHelpers => "Cut helpers",
                StopWork.SetOut => "Set out", StopWork.PickUp => "Pick up", _ => "Hold",
            };
            ImGui.SameLine(0f, S(6f));
            ImGui.SetNextItemWidth(S(130f));
            if (ImGui.BeginCombo($"##schedstopwork{id}.{k}", WorkName(s.Work)))
            {
                foreach (var work in Enum.GetValues<StopWork>())
                    if (ImGui.Selectable($"{WorkName(work)}##schedstopwork{work}", s.Work == work) && s.Work != work)
                        _change(d => Edit(d, id, x => With(x, s with { Work = work })));
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, S(6f));
            if (TextBox($"schedstopmin{id}.{k}", s.Minutes.ToString(c), S(40f), 4) is { } typed && int.TryParse(typed, out var minutes) && minutes is >= 0 and <= 600
                && minutes != s.Minutes)
                _change(d => Edit(d, id, x => With(x, s with { Minutes = minutes })));
            ImGui.SameLine(0f, S(6f));
            ImGui.TextColored(TextDim.Float4, "min");
            ImGui.SameLine(0f, S(8f));
            if (ImGui.SmallButton($"Remove##schedstopdel{id}.{k}"))
                _change(d => Edit(d, id, x => x with { Stops = [.. x.Stopping.Where((_, i) => i != at)] }));

            if (s.Work == StopWork.AddHelpers)
            {
                ImGui.Indent(S(24f));
                for (var u = 0; u < s.Helpers.Length; u++)
                {
                    var (h, hat) = (s.Helpers[u], u);
                    ScheduledStop Helped(ScheduledStop x, Func<ScheduledUnits[], ScheduledUnits[]> f) => x with { Helpers = f(x.Helpers) };
                    if (TextBox($"schedhelpers{id}.{k}.{u}", h.Count.ToString(c), S(50f), 4) is { } count && int.TryParse(count, out var n) && n is > 0 and <= 12 && n != h.Count)
                        _change(d => Edit(d, id, x => With(x, Helped(s, a => [.. a.Select((v, i) => i == hat ? v with { Count = n } : v)]))));
                    ImGui.SameLine(0f, S(8f));
                    ImGui.SetNextItemWidth(S(200f));
                    if (ImGui.BeginCombo($"##schedhelpermodel{id}.{k}.{u}", VehicleLibrary.Find(h.Model)?.Name ?? h.Model))
                    {
                        foreach (var m in models)
                            if (ImGui.Selectable($"{m.Name}##schedhelpermodel{m.Id}", m.Id == h.Model) && m.Id != h.Model)
                                _change(d => Edit(d, id, x => With(x, Helped(s, a => [.. a.Select((v, i) => i == hat ? v with { Model = m.Id } : v)]))));
                        ImGui.EndCombo();
                    }

                    ImGui.SameLine(0f, S(8f));
                    if (ImGui.SmallButton($"Remove##schedhelperdel{id}.{k}.{u}"))
                        _change(d => Edit(d, id, x => With(x, Helped(s, a => [.. a.Where((_, i) => i != hat)]))));
                }

                ImGui.BeginDisabled(models.Count == 0);
                if (ImGui.SmallButton($"Add helpers##schedhelperadd{id}.{k}"))
                    _change(d => Edit(d, id, x => With(x, s with { Helpers = [.. s.Helpers, new ScheduledUnits(models[0].Id, 1)] })));
                ImGui.EndDisabled();
                ImGui.Unindent(S(24f));
            }

        }

        var first = places.FirstOrDefault(l => l.Kind != LocationKind.Beyond);
        ImGui.BeginDisabled(first is null);
        if (ImGui.SmallButton($"Add stop##schedstopadd{id}"))
            _change(d => Edit(d, id, x => x with { Stops = [.. x.Stopping, new ScheduledStop(first!.Id, StopWork.CrewChange, 10, [])] }));
        ImGui.EndDisabled();
    }

    private static void Edit(LineData d, int id, Func<ScheduledTrain, ScheduledTrain> edit)
    {
        var at = d.Schedule.FindIndex(t => t.Id == id);
        if (at >= 0)
            d.Schedule[at] = edit(d.Schedule[at]);
    }

    private void UnitsRows(ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        var models = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Locomotive).OrderBy(v => v.Name).ToList();
        for (var k = 0; k < t.Units.Length; k++)
        {
            var (u, at) = (t.Units[k], k);
            if (TextBox($"schedunits{id}.{k}", u.Count.ToString(c), S(40f), 4) is { } count && int.TryParse(count, out var n) && n is > 0 and <= 12 && n != u.Count)
                EditScheduled(id, x => x with { Units = [.. x.Units.Select((v, i) => i == at ? v with { Count = n } : v)] });
            ImGui.SameLine(0f, S(8f));

            ImGui.SetNextItemWidth(S(200f));
            if (ImGui.BeginCombo($"##schedmodel{id}.{k}", VehicleLibrary.Find(u.Model)?.Name ?? u.Model))
            {
                foreach (var m in models)
                    if (ImGui.Selectable($"{m.Name}##schedmodel{m.Id}", m.Id == u.Model) && m.Id != u.Model)
                        EditScheduled(id, x => x with { Units = [.. x.Units.Select((v, i) => i == at ? v with { Model = m.Id } : v)] });
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, S(8f));
            if (ImGui.SmallButton($"Remove##schedunitsdel{id}.{k}"))
                EditScheduled(id, x => x with { Units = [.. x.Units.Where((_, i) => i != at)] });
        }

        ImGui.BeginDisabled(models.Count == 0);
        if (ImGui.SmallButton($"Add units##schedunitsadd{id}"))
            EditScheduled(id, x => x with { Units = [.. x.Units, new ScheduledUnits(models[0].Id, 1)] });
        ImGui.EndDisabled();
    }

    private void BlockRows(ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        var kinds = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Car).Select(v => v.KindName).Where(k => k.Length > 0).Distinct().Order().ToList();
        var commodities = Commodities.All.Select(m => m.Name).ToList();
        for (var k = 0; k < t.Blocks.Length; k++)
        {
            var (b, at) = (t.Blocks[k], k);
            ScheduledTrain With(ScheduledTrain x, ScheduledBlock now) => x with { Blocks = [.. x.Blocks.Select((v, i) => i == at ? now : v)] };
            if (TextBox($"schedcars{id}.{k}", b.Cars.ToString(c), S(40f), 4) is { } count && int.TryParse(count, out var n) && n is > 0 and <= Train.MostCars && n != b.Cars)
                EditScheduled(id, x => With(x, b with { Cars = n }));
            ImGui.SameLine(0f, S(6f));
            ImGui.SetNextItemWidth(S(160f));
            if (ImGui.BeginCombo($"##schedkind{id}.{k}", b.Kind))
            {
                ImGui.SeparatorText("Commodities");
                foreach (var m in commodities)
                    if (ImGui.Selectable($"{m}##schedcommodity{m}", m == b.Kind) && m != b.Kind)
                        EditScheduled(id, x => With(x, b with { Kind = m }));
                ImGui.SeparatorText("Car kinds");
                foreach (var kind in kinds)
                    if (ImGui.Selectable($"{kind}##schedkind{kind}", kind == b.Kind) && kind != b.Kind)
                        EditScheduled(id, x => With(x, b with { Kind = kind }));
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, S(6f));
            if (Pill($"schedloaded{id}.{k}", b.Loaded ? "Loaded" : "Empty", b.Loaded ? Clear : TextDim, S(64f)))
                EditScheduled(id, x => With(x, b with { Loaded = !b.Loaded }));
            ImGui.SameLine(0f, S(6f));
            if (TextBox($"schedto{id}.{k}", b.To, S(56f), 8) is { } to && to.ToUpperInvariant() != b.To)
                EditScheduled(id, x => With(x, b with { To = to.ToUpperInvariant() }));
            ImGui.SameLine(0f, S(6f));
            if (ImGui.SmallButton($"Remove##schedblockdel{id}.{k}"))
                EditScheduled(id, x => x with { Blocks = [.. x.Blocks.Where((_, i) => i != at)] });
        }

        var first = commodities.FirstOrDefault() ?? kinds.FirstOrDefault();
        ImGui.BeginDisabled(first is null);
        if (ImGui.SmallButton($"Add block##schedblockadd{id}"))
            EditScheduled(id, x => x with { Blocks = [.. x.Blocks, new ScheduledBlock(10, first!, true, "")] });
        ImGui.EndDisabled();
    }

    /// A rule's name and its Yes or No (green or red), clicked to change; whether it was.
    private static bool YesNo(string name, bool on, string id)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, name);
        ImGui.SameLine(S(190f));
        return Pill(id, on ? "Yes" : "No", on ? Clear : Stop, S(64f));
    }

    /// A generated train's length as it's dragged (its entry, shortest and longest, metres), set once let go; the lengths the sliders
    /// reach (metres: 500 ft to 15,000 ft).
    private (int Id, float Least, float Most)? _lengthHeld;
    private const double LengthLeast = 152.4, LengthMost = 4572.0;

    /// A generated train's rules: loaded, DP, tagged for industries (else its tags), its length, and the cars it may be made of.
    private void RulesPanel(ScheduledTrain t, ScheduledMade made)
    {
        var id = t.Id;
        void Edit(Func<ScheduledMade, ScheduledMade> edit) => EditScheduled(id, x => x.Made is { } m ? x with { Made = edit(m) } : x);
        Section("Special Rules");
        if (made.Type == ScheduledType.LightPower)
            return;
        if (YesNo("Loaded", made.Loaded, $"##schedloaded{id}"))
            Edit(m => m with { Loaded = !m.Loaded });
        if (YesNo("Allow DPUs", made.RearDp, $"##schedrear{id}"))
            Edit(m => m with { RearDp = !m.RearDp });
        if (YesNo("Allow Mid-Train DPUs", made.MidDp, $"##schedmid{id}"))
            Edit(m => m with { MidDp = !m.MidDp });
        if (YesNo("Tagged for Industries", made.ForIndustries, $"##schedind{id}"))
            Edit(m => m with { ForIndustries = !m.ForIndustries });
        ImGui.BeginDisabled(made.ForIndustries);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "Tags");
        ImGui.SameLine(S(190f));
        if (TextBox($"schedtags{id}", made.Tags, S(170f), 256) is { } tags && tags.ToUpperInvariant() != made.Tags)
            Edit(m => m with { Tags = tags.ToUpperInvariant() });
        ImGui.EndDisabled();

        // (How long it's made, shortest and longest: held while dragged, set once let go.)
        var (least, most) = MakeUp.LengthOf(made);
        var held = _lengthHeld is { } h && h.Id == id ? h : (Id: id, Least: (float)least, Most: (float)most);
        ImGui.Dummy(new float2(0f, S(4f)));
        var (shortest, longest) = (held.Least, held.Most);
        static string Shown(float metres) => RailWerkz.Core.Settings.Units.Length(metres);
        Slider($"##schedleast{id}", "Shortest", ref shortest, (float)LengthLeast, (float)LengthMost, S(360f), "", true, Shown);
        Slider($"##schedmost{id}", "Longest", ref longest, (float)LengthLeast, (float)LengthMost, S(360f), "", true, Shown);
        if (shortest != held.Least)
            longest = Math.Max(longest, shortest);
        else if (longest != held.Most)
            shortest = Math.Min(shortest, longest);
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _lengthHeld = shortest != held.Least || longest != held.Most || _lengthHeld is not null ? (id, shortest, longest) : null;
        else if (_lengthHeld is { } set && set.Id == id)
        {
            _lengthHeld = null;
            if (Math.Abs(set.Least - least) > 0.5 || Math.Abs(set.Most - most) > 0.5)
                Edit(m => m with { Least = set.Least, Most = set.Most });
        }

        // (The cars it may be made of, each included or not, by group.)
        var all = MakeUp.CarsFor(made.Type);
        ImGui.Dummy(new float2(0f, S(4f)));
        if (ImGui.Button($"Cars ({(made.Cars.Length == 0 ? all.Count : all.Count(v => made.Cars.Contains(v.Id)))} of {all.Count})##schedcarsopen{id}", new float2(S(254f), 0f)))
            ImGui.OpenPopup($"##schedcars{id}");
        ImGui.SetNextWindowSize(new float2(S(620f), S(460f)));
        if (!ImGui.BeginPopup($"##schedcars{id}"))
            return;
        Section($"{ScheduledMade.NameOf(made.Type)} Cars");
        var groups = all.Select(v => v.Group).Distinct().Order().ToList();
        if (!groups.Contains(_carsGroup))
            _carsGroup = groups.FirstOrDefault() ?? "";
        bool Included(VehicleDef v) => made.Cars.Length == 0 || made.Cars.Contains(v.Id);
        ImGui.BeginChild("##schedcarlist", new float2(S(420f), -ImGui.GetFrameHeightWithSpacing()), ImGuiChildFlags.Borders);
        if (ImGui.BeginTable("##schedcartable", 2, ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn("Car");
            ImGui.TableSetupColumn("Include", ImGuiTableColumnFlags.WidthFixed, S(72f));
            ImGui.TableHeadersRow();
            foreach (var v in all.Where(v => v.Group == _carsGroup).OrderBy(v => v.Name))
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Text.Float4, v.Name);
                ImGui.TableSetColumnIndex(1);
                var on = Included(v);
                if (Pill($"##schedcar{v.Id}", on ? "Yes" : "No", on ? Clear : Stop, S(64f)))
                {
                    var now = all.Where(x => x == v ? !on : Included(x)).Select(x => x.Id).ToArray();
                    Edit(m => m with { Cars = now.Length == all.Count ? [] : now });
                }
            }

            ImGui.EndTable();
        }

        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("##schedcargroups", new float2(0f, -ImGui.GetFrameHeightWithSpacing()));
        foreach (var g in groups)
            if (Segment($"{g}##schedcargroup{g}", g == _carsGroup, new float2(-1f, 0f), Accent))
                _carsGroup = g;
        ImGui.EndChild();
        if (ImGui.Button("Close##schedcarsclose", new float2(-1f, 0f)))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// The group of cars shown in the cars list.
    private string _carsGroup = "";

    /// A generated train's locomotive types, each Yes or No (as many of those as it needs are put on).
    private void LocoTypes(ScheduledTrain t)
    {
        var id = t.Id;
        var models = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Locomotive).OrderBy(v => v.Name).ToList();
        for (var k = 0; k < models.Count; k++)
        {
            var m = models[k];
            var on = t.Units.Any(u => u.Model == m.Id);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, m.Name);
            ImGui.SameLine(S(200f));
            if (Pill($"##schedloco{id}.{m.Id}", on ? "Yes" : "No", on ? Clear : Stop, S(56f)))
                EditScheduled(id, x => x with { Units = on ? [.. x.Units.Where(u => u.Model != m.Id)] : [.. x.Units, new ScheduledUnits(m.Id, 1)] });
        }

        // (The railroads its engines may be painted for, each Yes or No.)
        if (t.Made is not { } made)
            return;
        ImGui.Dummy(new float2(0f, S(4f)));
        foreach (var road in MakeUp.Roads)
        {
            var on = !made.Off.Contains(road);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, road);
            ImGui.SameLine(S(200f));
            if (Pill($"##schedroad{id}.{road}", on ? "Yes" : "No", on ? Clear : Stop, S(56f)))
                EditScheduled(id, x => x with { Made = x.Made! with { RoadsOff = on ? [.. x.Made.Off, road] : [.. x.Made.Off.Where(r => r != road)] } });
        }
    }
}
