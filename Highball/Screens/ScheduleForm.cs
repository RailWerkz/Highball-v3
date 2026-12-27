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
/// where it's put on (as its symbol comes on, or set) and where it's going (as its symbol goes, Sim.Symbols.Ends),
/// its engines (a saved train's, or units by model and count) and its cars (a saved train's, or blocks of a kind or commodity).
public sealed class ScheduleForm
{
    private LineData _lines = new();
    private Action<Action<LineData>> _change = _ => { };

    /// How wide it's laid out at 1080 lines, and how tall it came to when last drawn.
    public const float Across = 1470f;
    public float Tall { get; private set; } = 420f;

    /// What it's drawn on, and how large (its size at 1080 lines, or less where there isn't the width).
    private ImDrawListPtr _draw;
    private float _k = 1f;

    /// The text boxes being typed in (by their ids): what each was filled from, and its text.
    private readonly Dictionary<string, (string From, ImInputString Buffer)> _textBoxes = [];

    /// A box of text filled from what's given (refilled when that changes, unless it's being typed in): what's typed (trimmed), once
    /// it's entered or clicked away from after an edit; else null.
    private string? TextBox(string id, string current, float2 at, float width, int most = 64, string hint = "")
    {
        if (!_textBoxes.TryGetValue(id, out var box) || (box.From != current && box.Buffer.ToString() == box.From))
            _textBoxes[id] = box = (current, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(current)));
        if (!Instruments.Box(_draw, $"##{id}", box.Buffer, at, at + new float2(width, Column.Tall) * _k, _k, hint, all: true))
            return null;
        var typed = box.Buffer.ToString().Trim();
        _textBoxes[id] = (typed, new ImInputString(most, System.Text.Encoding.UTF8.GetBytes(typed)));
        return typed;
    }

    /// A key, so wide, from here.
    private bool Key(string id, string words, float2 at, float width, bool on = false) =>
        Instruments.Key(_draw, $"##{id}", words, at, at + new float2(width, Column.Tall) * _k, _k, on);

    /// A choice from a list, so wide, from here.
    private void Drop(string id, string shown, float2 at, float width, Action listed) => Instruments.Drop(_draw, $"##{id}", shown, at, at + new float2(width, Column.Tall) * _k, _k, listed);

    private int _schedulePicked;

    /// The trains saved (ConsistFiles), read again every few seconds while the page is shown.
    private List<SavedConsist> _savedTrains = [];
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

    /// The schedule drawn and written in the room there is in the window it's in, each change made through change (to the line data
    /// given): its trains down the left, the one picked beside them.
    public void Draw(LineData lines, Action<Action<LineData>> change)
    {
        (_lines, _change, _draw) = (lines, change, ImGui.GetWindowDrawList());
        _k = Math.Clamp(ImGui.GetContentRegionAvail().X / Across, S(0.62f), S(1f));
        var c = CultureInfo.InvariantCulture;
        if (Environment.TickCount64 - _savedTrainsRead > SavedTrainsEvery)
            (_savedTrains, _savedTrainsRead) = (ConsistFiles.All(), Environment.TickCount64);
        ImGui.PushFont(WordFont, 14f * _k);
        var at = ImGui.GetCursorScreenPos();
        var end = Trains(at, c);
        if (_lines.Schedule.FirstOrDefault(t => t.Id == _schedulePicked) is { } picked)
        {
            ImGui.PushID(picked.Id);
            var (a, b) = (new Column(_draw, at + new float2(466f, 0f) * _k, 489f * _k, _k), new Column(_draw, at + new float2(981f, 0f) * _k, 489f * _k, _k) { Named = 130f });
            TrainAndStops(a, picked, c);
            Rules(b, picked, c);
            end = MathF.Max(end, MathF.Max(a.Y, b.Y));
            ImGui.PopID();
        }

        // (As long and as wide as what's in it, for the window it's in to scroll.)
        Tall = (end - at.Y) / _k + 4f;
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new float2(Across * _k - 1f, MathF.Max(end - at.Y, 1f)));
        ImGui.PopFont();
    }

    /// The trains by the time they're due, down the left: when, what, from where to where, and what kind. How far down they reach.
    private float Trains(float2 at, CultureInfo c)
    {
        const float Wide = 440f, Row = 30f, Most = 13f;
        (string Name, float At)[] columns = [("Due", 14f), ("Symbol", 80f), ("Route", 154f), ("Type", 314f), ("", Wide - 4f)];
        static string Code(LineLocation? l) => l is null ? "" : l.Code.Length > 0 ? l.Code : l.Name;
        var trains = _lines.Schedule.OrderBy(t => t.Hour).ThenBy(t => t.Symbol).ToList();
        for (var i = 0; i < columns.Length; i++)
            Instruments.Words(_draw, 14f * _k, at + new float2(columns[i].At, 3f) * _k, TextDim, columns[i].Name);
        var tall = Math.Clamp(trains.Count, 1, Most) * Row + 2f;
        var (min, max) = (at + new float2(0f, 26f) * _k, at + new float2(Wide, 26f + tall) * _k);
        Bevel(_draw, min, max, Well, true);
        ImGui.SetCursorScreenPos(min + new float2(_k, _k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * _k);
        if (ImGui.BeginChild("##schedule", max - min - new float2(2f * _k, 2f * _k)))
        {
            var (list, from, wide) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail().X);
            for (var i = 0; i < trains.Count; i++)
            {
                var (t, a) = (trains[i], from + new float2(0f, i * Row * _k));
                var b = a + new float2(wide, Row * _k);
                ImGui.SetCursorScreenPos(a);
                if (ImGui.InvisibleButton($"##scheduled{t.Id}", b - a))
                    _schedulePicked = t.Id;
                var on = t.Id == _schedulePicked;
                Instruments.Row(list, a, b, _k, on, ImGui.IsItemHovered(), "");
                var ends = Scheduler.EndsOf(_lines, t);
                var (start, stop) = (Code(ends.From), Code(ends.To));
                string[] cells =
                [
                    HourText(t.Hour), t.Symbol, start.Length + stop.Length > 0 ? $"{start} to {stop}" : "",
                    t.Made is { } made ? ScheduledMade.NameOf(made.Type) : t.CarsTrain.Length > 0 ? t.CarsTrain : t.Outbound ? "Outbound" : "Blocks",
                ];
                for (var n = 0; n < cells.Length; n++)
                    Instruments.Clipped(list, n < 2 ? Mono : WordFont, (n < 2 ? 14f : 15f) * _k, new float2(min.X + columns[n].At * _k, a.Y + 6f * _k), min.X + (columns[n + 1].At - 6f) * _k,
                        on ? OnAccent : Text, cells[n]);
            }

            ImGui.SetCursorScreenPos(from + new float2(0f, MathF.Max(trains.Count * Row * _k - 1f, 0f)));
            ImGui.Dummy(new float2(1f, 1f));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();

        var keys = new Column(_draw, new float2(at.X, max.Y + 6f * _k), Wide * _k, _k);
        var key = keys.Keys("schedule", new KeyOf("New train"), new KeyOf("Delete", Enabled: _lines.Schedule.Any(t => t.Id == _schedulePicked)));
        if (key == 0)
            _change(d =>
            {
                _schedulePicked = d.NextId;
                d.Schedule.Add(new ScheduledTrain(d.NextId++, "", 12.0, RunDays.Daily, "", "", [], "", []));
            });
        else if (key == 1)
        {
            var gone = _schedulePicked;
            _change(d => d.Schedule.RemoveAll(x => x.Id == gone));
        }

        return keys.Y;
    }

    /// The picked train: its symbol, when it's due and the days it runs, where it comes on and goes off, what kind it is; and its stops.
    /// Each change made as it's let go of.
    private void TrainAndStops(Column page, ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        float2 At(float x) => new(page.X + x * _k, page.Y);
        void Label(string words) => Instruments.Words(_draw, 14f * _k, At(0f) + new float2(0f, 6f * _k), TextDim, words);
        void Next() => page.Space(Column.Pitch);
        var right = page.X + page.Width;

        page.Heading("Train");
        Label("Symbol");
        // (A symbol typed: a train made up takes the kind of train it says.)
        if (TextBox("schedsymbol", t.Symbol, At(104f), 130f, TagCommand.Longest) is { } symbol && symbol.ToUpperInvariant() != t.Symbol)
        {
            var upper = symbol.ToUpperInvariant();
            var kind = Symbols.TypeOf(upper, _lines);
            EditScheduled(id, x => x with
            {
                Symbol = upper,
                Made = x.Made is { } m && kind is var (type, loaded) && (m.Type != type || m.Loaded != loaded) ? m with { Type = type, Loaded = loaded, Cars = [] } : x.Made,
            });
        }

        var ends = Symbols.Ends(t.Symbol, _lines);
        var reads = ends.Reading is not { } reading ? "" : string.Join(", ", new[]
        {
            ends.Listed is { } listed ? string.Join(" ", new[] { listed.Railroad, listed.Type, listed.Direction }.Where(s => s.Length > 0)) : null,
            reading.Class is { } cls ? $"{cls}{(reading.Priority is { } p ? $" (priority {p})" : "")}" : null,
            ends.Listed is { Origin.Length: > 0 } o ? $"from {o.Origin}" : null,
            ends.Listed is { Destination.Length: > 0 } d ? $"to {d.Destination}" : null,
        }.Where(s => s is { Length: > 0 }));
        // (What it reads as beside it, or under it where that's too long.)
        var beside = Canvas.TextSize(WordFont, 14f * _k, reads).X <= right - At(246f).X;
        if (beside)
            Instruments.Words(_draw, 14f * _k, At(246f) + new float2(0f, 6f * _k), TextDim, reads);
        Next();
        if (!beside)
        {
            var under = page.Beside(104f, -2f);
            under.Said(reads, TextDim);
            page.Y = under.Y;
        }

        Label("Due");
        if (TextBox("schedhour", HourText(t.Hour), At(104f), 80f, 8) is { } typed && TypedHour(typed) is { } hour && Math.Abs(hour - t.Hour) > 1e-9)
            EditScheduled(id, x => x with { Hour = hour });
        var days = Enum.GetValues<RunDays>();
        for (var i = 0; i < days.Length; i++)
        {
            var day = days[i];
            if (Key($"scheddays{i}", day == RunDays.Daily ? "Every day" : day == RunDays.Weekdays ? "Weekdays" : "Dates", At(187f + i * 101f), 99f, t.Days == day) && t.Days != day)
                EditScheduled(id, x => x with { Days = day });
        }

        Next();
        if (t.Days == RunDays.Dates)
        {
            Label("Dates");
            if (TextBox("scheddates", t.Dates, At(104f), 385f, 256, "yyyy-mm-dd") is { } dates && dates != t.Dates)
                EditScheduled(id, x => x with { Dates = dates });
            Next();
        }

        // (Where it's put on and where it's going: as its symbol comes on and goes off the route.)
        void End(string name, LineLocation? place, string why)
        {
            Label(name);
            var x = At(104f);
            var down = new float2(0f, 6f * _k);
            if (place is not null)
            {
                Instruments.Clipped(_draw, WordFont, 15f * _k, x + down, right, Text, place.Name);
                x.X += Canvas.TextSize(WordFont, 15f * _k, place.Name).X + 10f * _k;
            }

            Instruments.Clipped(_draw, WordFont, 14f * _k, x + down, right, TextDim, why);
            ImGui.SetCursorScreenPos(At(104f));
            ImGui.Dummy(new float2(right - At(104f).X, Column.Tall * _k));
            if (x.X + Canvas.TextSize(WordFont, 14f * _k, why).X > right && ImGui.IsItemHovered())
                ImGui.SetTooltip(why.Replace("%", "%%"));
            Next();
        }

        End("From", ends.In, ends.InWhy);
        End("To", ends.Out, ends.OutWhy);

        // (What it is: a generated type, its blocks, or a saved train's cars.)
        Label("Type");
        Drop("schedtype", t.Made is { } made ? ScheduledMade.NameOf(made.Type) : t.CarsTrain.Length > 0 ? t.CarsTrain : "Blocks", At(104f), 385f, () =>
        {
            foreach (var type in Enum.GetValues<ScheduledType>())
                if (ImGui.Selectable($"{ScheduledMade.NameOf(type)}##schedtype{type}", t.Made?.Type == type) && t.Made?.Type != type)
                    EditScheduled(id, x => x with
                    {
                        CarsTrain = "", PowerTrain = "",
                        Made = x.Made is { } m ? m with { Type = type, Cars = [], Least = 0.0, Most = 0.0 } : new ScheduledMade(type, [], true, true, "", true, false),
                    });
            ImGui.Separator();
            if (ImGui.Selectable("Blocks##schedtypeblocks", t.Made is null && t.CarsTrain.Length == 0) && (t.Made is not null || t.CarsTrain.Length > 0))
                EditScheduled(id, x => x with { CarsTrain = "", Made = null });
            foreach (var saved in _savedTrains.Where(st => st.Cars.Any(car => !Engine(car))))
                if (ImGui.Selectable($"{saved.Name}##schedtypesaved{saved.Name}", t.Made is null && saved.Name == t.CarsTrain) && (t.Made is not null || saved.Name != t.CarsTrain))
                    EditScheduled(id, x => x with { CarsTrain = saved.Name, Made = null });
        });
        Next();

        page.Heading("Stops");
        Stops(page, t, c);
    }

    private static bool Engine(CarSpec car) => VehicleLibrary.Find(car.Vehicle)?.Kind == VehicleKind.Locomotive;

    private static List<VehicleDef> Models() => [.. VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Locomotive).OrderBy(v => v.Name)];

    private static string WorkName(StopWork work) => work switch
    {
        StopWork.CrewChange => "Crew change", StopWork.AddHelpers => "Add helpers", StopWork.CutHelpers => "Cut helpers",
        StopWork.SetOut => "Set out", StopWork.PickUp => "Pick up", _ => "Hold",
    };

    /// Its stops, in order: each one's place, its work, how long it stands there (minutes), and the helpers it puts on.
    private void Stops(Column page, ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        float2 At(float x) => new(page.X + x * _k, page.Y);
        var places = _lines.Locations.OrderBy(l => l.Line).ThenBy(l => l.Name).ToList();
        var stops = t.Stopping;
        for (var i = 0; i < stops.Length; i++)
        {
            var (s, at) = (stops[i], i);
            ScheduledTrain With(ScheduledTrain x, ScheduledStop now) => x with { Stops = [.. x.Stopping.Select((v, n) => n == at ? now : v)] };
            ImGui.PushID(i);
            Drop("schedstop", LocationName(s.Place), At(0f), 228f, () =>
            {
                foreach (var l in places.Where(l => l.Kind != LocationKind.Beyond))
                    if (ImGui.Selectable($"{LocationName(l.Id)}##schedstopplace{l.Id}", l.Id == s.Place) && l.Id != s.Place)
                        EditScheduled(id, x => With(x, s with { Place = l.Id }));
            });
            Drop("schedstopwork", WorkName(s.Work), At(231f), 140f, () =>
            {
                foreach (var work in Enum.GetValues<StopWork>())
                    if (ImGui.Selectable($"{WorkName(work)}##schedstopwork{work}", s.Work == work) && s.Work != work)
                        EditScheduled(id, x => With(x, s with { Work = work }));
            });
            if (TextBox("schedstopmin", s.Minutes.ToString(c), At(374f), 80f, 4) is { } typed && int.TryParse(typed, out var minutes) && minutes is >= 0 and <= 600 && minutes != s.Minutes)
                EditScheduled(id, x => With(x, s with { Minutes = minutes }));
            Instruments.Figures(_draw, 14f * _k, At(446f) + new float2(0f, 6f * _k), TextDim, "min", Align.Right);
            if (Cross("schedstopdel", At(457f)))
                EditScheduled(id, x => x with { Stops = [.. x.Stopping.Where((_, n) => n != at)] });
            page.Space(Column.Pitch);

            if (s.Work == StopWork.AddHelpers)
                Units(page, "schedhelper", Beside, s.Helpers, "Add helpers", helpers => EditScheduled(id, x => With(x, s with { Helpers = helpers })), c);
            ImGui.PopID();
        }

        var first = places.FirstOrDefault(l => l.Kind != LocationKind.Beyond);
        ImGui.BeginDisabled(first is null);
        if (Key("schedstopadd", "Add a stop", At(0f), Beside - 3f) && first is not null)
            EditScheduled(id, x => x with { Stops = [.. x.Stopping, new ScheduledStop(first.Id, StopWork.CrewChange, 10, [])] });
        ImGui.EndDisabled();
        page.Space(Column.Pitch);
    }

    /// What takes a row off: a key with a cross on it.
    private bool Cross(string id, float2 at)
    {
        var pressed = Key(id, "", at, 32f);
        var (a, b) = (at + new float2(12f, 10f) * _k, at + new float2(20f, 18f) * _k);
        _draw.AddLine(a, b, Text, 1.6f * _k);
        _draw.AddLine(new float2(a.X, b.Y), new float2(b.X, a.Y), Text, 1.6f * _k);
        return pressed;
    }

    /// Where a stop's work is, past its place: its helpers stand under that, and the keys adding to it under its place, as wide.
    private const float Beside = 231f;

    /// Units by model, so far in: how many of each, and a key adding another model, under them, or beside the first where they're set in.
    private void Units(Column page, string name, float into, ScheduledUnits[] units, string add, Action<ScheduledUnits[]> set, CultureInfo c)
    {
        var models = Models();
        var first = page.Y;
        float2 At(float x) => new(page.X + (into + x) * _k, page.Y);
        for (var i = 0; i < units.Length; i++)
        {
            var (u, at) = (units[i], i);
            ImGui.PushID(i);
            if (TextBox($"{name}count{into}", u.Count.ToString(c), At(0f), 56f, 4) is { } count && int.TryParse(count, out var n) && n is > 0 and <= 12 && n != u.Count)
                set([.. units.Select((v, k) => k == at ? v with { Count = n } : v)]);
            Drop($"{name}model", VehicleLibrary.Find(u.Model)?.Name ?? u.Model, At(59f), 395f - into, () =>
            {
                foreach (var m in models)
                    if (ImGui.Selectable($"{m.Name}##{m.Id}", m.Id == u.Model) && m.Id != u.Model)
                        set([.. units.Select((v, k) => k == at ? v with { Model = m.Id } : v)]);
            });
            if (Cross($"{name}del", At(457f - into)))
                set([.. units.Where((_, k) => k != at)]);
            ImGui.PopID();
            page.Space(Column.Pitch);
        }

        // (Beside the first of them, or with none, on a row of its own.)
        var beside = into > 0f;
        var key = beside ? new float2(page.X, first) : At(0f);
        ImGui.BeginDisabled(models.Count == 0);
        if (Key($"{name}add", add, key, beside ? into - 3f : 489f) && models.Count > 0)
            set([.. units, new ScheduledUnits(models[0].Id, 1)]);
        ImGui.EndDisabled();
        if (!beside || units.Length == 0)
            page.Space(Column.Pitch);
    }

    /// A generated train's length as it's dragged (its entry, shortest and longest, metres), set once let go; the lengths the sliders
    /// reach (metres: 500 ft to 15,000 ft).
    private (int Id, float Least, float Most)? _lengthHeld;
    private const float LengthLeast = 152.4f, LengthMost = 4572f;

    /// The picked train's cars (a generated train's rules, or its blocks), and its locomotives.
    private void Rules(Column page, ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        if (t.Made is { } rules)
        {
            if (rules.Type != ScheduledType.LightPower)
                Cars(page, t, rules);
            page.Heading("Locomotives");
            LocoTypes(page, t, rules);
            return;
        }

        if (t.CarsTrain.Length == 0)
        {
            page.Heading("Blocks");
            Blocks(page, t, c);
        }

        // (Its units by model, or a saved train's.)
        page.Heading("Locomotives");
        Instruments.Words(_draw, 14f * _k, new float2(page.X, page.Y + 6f * _k), TextDim, "Engines");
        const string Own = "Units by model";
        Drop("schedengines", t.PowerTrain.Length == 0 ? Own : t.PowerTrain, new float2(page.X + 130f * _k, page.Y), 359f, () =>
        {
            if (ImGui.Selectable($"{Own}##schedenginesown", t.PowerTrain.Length == 0) && t.PowerTrain.Length > 0)
                EditScheduled(id, x => x with { PowerTrain = "" });
            foreach (var saved in _savedTrains.Where(st => st.Cars.Any(Engine)))
                if (ImGui.Selectable($"{saved.Name}##schedengines{saved.Name}", saved.Name == t.PowerTrain) && saved.Name != t.PowerTrain)
                    EditScheduled(id, x => x with { PowerTrain = saved.Name });
        });
        page.Space(Column.Pitch);
        if (t.PowerTrain.Length == 0)
            Units(page, "schedunits", 0f, t.Units, "Add units", units => EditScheduled(id, x => x with { Units = units }), c);
    }

    /// Its blocks: how many cars, of what kind or carrying what, loaded or empty, and where to.
    private void Blocks(Column page, ScheduledTrain t, CultureInfo c)
    {
        var id = t.Id;
        float2 At(float x) => new(page.X + x * _k, page.Y);
        var kinds = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Car).Select(v => v.KindName).Where(k => k.Length > 0).Distinct().Order().ToList();
        var commodities = Commodities.All.Select(m => m.Name).ToList();
        for (var i = 0; i < t.Blocks.Length; i++)
        {
            var (b, at) = (t.Blocks[i], i);
            ScheduledTrain With(ScheduledTrain x, ScheduledBlock now) => x with { Blocks = [.. x.Blocks.Select((v, n) => n == at ? now : v)] };
            ImGui.PushID(i);
            if (TextBox($"schedcars{i}", b.Cars.ToString(c), At(0f), 56f, 4) is { } count && int.TryParse(count, out var n) && n is > 0 and <= Train.MostCars && n != b.Cars)
                EditScheduled(id, x => With(x, b with { Cars = n }));
            Drop("schedkind", b.Kind, At(59f), 200f, () =>
            {
                ImGui.SeparatorText("Commodities");
                foreach (var m in commodities)
                    if (ImGui.Selectable($"{m}##schedcommodity{m}", m == b.Kind) && m != b.Kind)
                        EditScheduled(id, x => With(x, b with { Kind = m }));
                ImGui.SeparatorText("Car kinds");
                foreach (var kind in kinds)
                    if (ImGui.Selectable($"{kind}##schedkind{kind}", kind == b.Kind) && kind != b.Kind)
                        EditScheduled(id, x => With(x, b with { Kind = kind }));
            });
            if (Key("schedempty", "Empty", At(262f), 58f, !b.Loaded) && b.Loaded)
                EditScheduled(id, x => With(x, b with { Loaded = false }));
            if (Key("schedloaded", "Loaded", At(322f), 62f, b.Loaded) && !b.Loaded)
                EditScheduled(id, x => With(x, b with { Loaded = true }));
            if (TextBox($"schedto{i}", b.To, At(387f), 67f, 8, "To") is { } to && to.ToUpperInvariant() != b.To)
                EditScheduled(id, x => With(x, b with { To = to.ToUpperInvariant() }));
            if (Cross("schedblockdel", At(457f)))
                EditScheduled(id, x => x with { Blocks = [.. x.Blocks.Where((_, n) => n != at)] });
            ImGui.PopID();
            page.Space(Column.Pitch);
        }

        var first = commodities.FirstOrDefault() ?? kinds.FirstOrDefault();
        if (page.Keys("schedblockadd", new KeyOf("Add a block", Enabled: first is not null)) == 0)
            EditScheduled(id, x => x with { Blocks = [.. x.Blocks, new ScheduledBlock(10, first!, true, "")] });
    }

    /// A generated train's rules: loaded, tagged for industries (else its tags), DP, its length, and the cars it may be made of.
    private void Cars(Column page, ScheduledTrain t, ScheduledMade made)
    {
        var id = t.Id;
        void Edit(Func<ScheduledMade, ScheduledMade> edit) => EditScheduled(id, x => x.Made is { } m ? x with { Made = edit(m) } : x);
        void YesNo(string name, string key, bool on, Func<ScheduledMade, bool, ScheduledMade> set)
        {
            if (page.Keys(name, key, new KeyOf("No", !on), new KeyOf("Yes", on)) is var yes and >= 0 && yes == 1 != on)
                Edit(m => set(m, yes == 1));
        }

        page.Heading("Cars");
        YesNo("Loaded", "schedloaded", made.Loaded, (m, v) => m with { Loaded = v });
        YesNo("For industries", "schedind", made.ForIndustries, (m, v) => m with { ForIndustries = v });
        YesNo("Rear DP", "schedrear", made.RearDp, (m, v) => m with { RearDp = v });
        YesNo("Mid DP", "schedmid", made.MidDp, (m, v) => m with { MidDp = v });
        ImGui.BeginDisabled(made.ForIndustries);
        Instruments.Words(_draw, 14f * _k, new float2(page.X, page.Y + 6f * _k), TextDim, "Tags");
        if (TextBox("schedtags", made.Tags, new float2(page.X + 130f * _k, page.Y), 359f, 256) is { } tags && tags.ToUpperInvariant() != made.Tags)
            Edit(m => m with { Tags = tags.ToUpperInvariant() });
        ImGui.EndDisabled();
        page.Space(Column.Pitch);

        // (How long it's made, shortest and longest: held while dragged, set once let go.)
        var (least, most) = MakeUp.LengthOf(made);
        var held = _lengthHeld is { } h && h.Id == id ? h : (Id: id, Least: (float)least, Most: (float)most);
        static float Share(float metres) => Math.Clamp((metres - LengthLeast) / (LengthMost - LengthLeast), 0f, 1f);
        static float Metres(float share) => LengthLeast + share * (LengthMost - LengthLeast);
        var (shortAt, longAt) = (Share(held.Least), Share(held.Most));
        var (shortTo, longTo) = (page.Slide("Shortest", "schedleast", shortAt, _ => RailWerkz.Core.Settings.Units.Length(held.Least)),
            page.Slide("Longest", "schedmost", longAt, _ => RailWerkz.Core.Settings.Units.Length(held.Most)));
        var (shortest, longest) = (shortTo != shortAt ? Metres(shortTo) : held.Least, longTo != longAt ? Metres(longTo) : held.Most);
        if (shortest != held.Least)
            longest = Math.Max(longest, shortest);
        else if (longest != held.Most)
            shortest = Math.Min(shortest, longest);
        var changed = shortest != held.Least || longest != held.Most;
        if (changed || ImGui.IsMouseDown(ImGuiMouseButton.Left) && _lengthHeld is not null)
            _lengthHeld = (id, shortest, longest);
        else if (_lengthHeld is { } set && set.Id == id)
        {
            _lengthHeld = null;
            if (Math.Abs(set.Least - least) > 0.5 || Math.Abs(set.Most - most) > 0.5)
                Edit(m => m with { Least = set.Least, Most = set.Most });
        }

        var all = MakeUp.CarsFor(made.Type);
        if (page.Keys("schedcarsopen", new KeyOf($"Pick car types, {(made.Cars.Length == 0 ? all.Count : all.Count(v => made.Cars.Contains(v.Id)))} of {all.Count}")) == 0)
            ImGui.OpenPopup("##schedcars");
        CarTypes(made, all, Edit);
    }

    /// The cars a generated train may be made of, by group, each ticked where it's one of them.
    private void CarTypes(ScheduledMade made, IReadOnlyList<VehicleDef> all, Action<Func<ScheduledMade, ScheduledMade>> edit)
    {
        var size = new float2(640f, 460f) * _k;
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 0f);
        if (ImGui.BeginPopup("##schedcars"))
        {
            var (was, at) = (_draw, ImGui.GetWindowPos());
            _draw = ImGui.GetWindowDrawList();
            Bevel(_draw, at, at + size, Surface.WithAlpha(1f), false);
            _draw.AddText(PlateFont, 16.5f * _k * HeadingScale, at + new float2(14f, 13f) * _k, Accent, ScheduledMade.NameOf(made.Type));
            if (SidePanel.Cross(_draw, at + new float2(634f, 10f) * _k, _k))
                ImGui.CloseCurrentPopup();
            var groups = all.Select(v => v.Group).Distinct().Order().ToList();
            if (!groups.Contains(_carsGroup))
                _carsGroup = groups.FirstOrDefault() ?? "";
            bool Included(VehicleDef v) => made.Cars.Length == 0 || made.Cars.Contains(v.Id);
            var side = new Column(_draw, at + new float2(14f, 50f) * _k, 190f * _k, _k);
            if (side.List("schedcargroups", 396f, groups.Count, i => VehicleLibrary.GroupName(groups[i]), null, groups.IndexOf(_carsGroup)) is (var row and >= 0, _))
                _carsGroup = groups[row];
            var (min, max) = (at + new float2(212f, 50f) * _k, at + new float2(626f, 446f) * _k);
            Bevel(_draw, min, max, Well, true);
            ImGui.SetCursorScreenPos(min + new float2(_k, _k));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * _k);
            if (ImGui.BeginChild("##schedcarlist", max - min - new float2(2f * _k, 2f * _k)))
            {
                var (list, tick) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new float2(12f, 8f) * _k);
                foreach (var v in all.Where(v => v.Group == _carsGroup).OrderBy(v => v.Name))
                {
                    var on = Included(v);
                    if (Instruments.Tick(list, $"##schedcar{v.Id}", v.Name, on, tick, _k).Clicked)
                    {
                        var now = all.Where(x => x == v ? !on : Included(x)).Select(x => x.Id).ToArray();
                        edit(m => m with { Cars = now.Length == all.Count ? [] : now });
                    }

                    tick.Y += 27f * _k;
                }

                ImGui.SetCursorScreenPos(tick);
                ImGui.Dummy(new float2(1f, 1f));
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
            _draw = was;
            ImGui.EndPopup();
        }

        ImGui.PopStyleVar(3);
    }

    /// The group of cars shown in the cars list.
    private string _carsGroup = "";

    /// A generated train's locomotive types, each ticked where it may have them (as many of those as it needs are put on), and the
    /// railroads they may be painted for.
    private void LocoTypes(Column page, ScheduledTrain t, ScheduledMade made)
    {
        var id = t.Id;
        var models = Models();
        for (var i = 0; i < models.Count; i++)
        {
            var m = models[i];
            var on = t.Units.Any(u => u.Model == m.Id);
            if (Instruments.Tick(_draw, $"##schedloco{m.Id}", m.Name, on, new float2(page.X + i % 2 * 252f * _k, page.Y + i / 2 * 26f * _k), _k).Clicked)
                EditScheduled(id, x => x with { Units = on ? [.. x.Units.Where(u => u.Model != m.Id)] : [.. x.Units, new ScheduledUnits(m.Id, 1)] });
        }

        page.Space((models.Count + 1) / 2 * 26f + 4f);
        page.Label("Railroads");
        var at = new float2(page.X, page.Y);
        foreach (var road in MakeUp.Roads)
        {
            if (at.X > page.X && at.X + 30f * _k + Canvas.TextSize(WordFont, 15f * _k, road).X > page.X + page.Width)
                at = new float2(page.X, at.Y + 26f * _k);
            var on = !made.Off.Contains(road);
            var (clicked, right) = Instruments.Tick(_draw, $"##schedroad{road}", road, on, at, _k);
            if (clicked)
                EditScheduled(id, x => x.Made is { } m ? x with { Made = m with { RoadsOff = on ? [.. m.Off, road] : [.. m.Off.Where(r => r != road)] } } : x);
            at.X = right + 20f * _k;
        }

        page.Y = at.Y + 27f * _k;
    }
}
