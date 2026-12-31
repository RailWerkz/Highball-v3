using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F2 in a game: the Consist Creator, making up a train, across the foot of the screen (FootPanel). Down its left the groups of
/// vehicles (Locomotives, Passenger, then each kind of freight car: VehicleLibrary.Groups); beside them the vehicles in the group picked, each its
/// picture, one picked with a click and put on behind the car picked in the train with another; along under them the train, front
/// first, each car its picture. On the right the car picked: its livery, its load (75 to 100% full, at random), its way round, moving
/// it along the train, another like it put behind it, taking it off; and the picked vehicle put on ahead of it or behind it (at the
/// train's front or end with none picked). Over it all, the saved consist it was opened from (ConsistFiles), the others saved to open in
/// its place, its name and Save consist (as it's made up here: each car's livery, load and way round; with the road numbers,
/// destinations and symbol of the player's train on the track where that's the same vehicles in the same order). Under it, what the
/// train comes to; Load all loads every car that takes a load (each at random), Clear takes every car off; and placing it on the
/// track, cold or hot: the window's put away while the track's clicked (the game screen shows where the train would go); once it's
/// placed it stays put away (F2 brings it back), and Delete stops placing and brings it back (Placing). Save as
/// train ticked, it's saved where it's placed too, under a name of its own (TrainFiles).
public sealed class ConsistWindow
{
    public bool Shown { get; private set; }

    /// The train being made up, front first.
    public List<TrainCar> Cars { get; } = [];

    /// Waiting for a click on the track to put the train there (until it's put on, or Delete's pressed).
    public bool Placing { get; set; }

    /// Whether the train being placed goes on hot (its engines running, its air charged), else cold and dark.
    public bool Hot { get; private set; }

    /// The train's been put on the track: placing done, and the window left put away.
    public void Placed() => (Placing, Shown, _asTrain) = (false, false, false);

    /// What the train's to be saved as where it's placed (none: it isn't).
    public string? SaveAs => _asTrain && ConsistFiles.Fit(_trainName.ToString()) is { Length: > 0 } name ? name : null;

    /// The symbol the train's put on with (the train opened's).
    public string Symbol { get; private set; } = "";

    private int _vehicle, _car = -1;
    private string _group = VehicleLibrary.Groups[0];

    /// The name it's saved under, the saved consist it was opened from (or last saved as), the consists saved (read again as it's shown, and
    /// once one's saved), and what came of the last save.
    private ImInputString _name = new(ConsistFiles.LongestName + 1, []);
    private string? _opened;
    private List<SavedConsist> _saved = [];
    private (string Text, bool Failed)? _savedNote;

    /// Whether it's saved as a train where it's placed, and the name for that.
    private bool _asTrain;
    private ImInputString _trainName = Named("");

    private static ImInputString Named(string name) => new(ConsistFiles.LongestName + 1, System.Text.Encoding.UTF8.GetBytes(name));

    private readonly FootPanel _panel = new(668f, 570f);

    /// Where it is, for what's to keep clear of it.
    public FootPanel Panel => _panel;

    /// A car of each kind, for its picture.
    private readonly Dictionary<string, TrainCar> _pictured = [];

    /// The car picked to be scrolled to in the train's list once it's next drawn (it's been added or moved), if it's out of sight.
    private bool _reveal;

    public void Update()
    {
        if (Bindings.Pressed("Window.Consist"))
            Toggle();
    }

    /// Shown or put away (its key, or the menu bar's Train menu); not while a train's being placed.
    public void Toggle()
    {
        if (Placing)
            return;
        Shown = !Shown;
        Sfx.Toggle();
        if (Shown)
            _saved = ConsistFiles.All();
    }

    /// A saved consist made up (its cars, its symbol), in place of the one being made up, and the window shown.
    public void Open(SavedConsist train)
    {
        Cars.Clear();
        Cars.AddRange(train.Cars.Select(c => c.Make()).OfType<TrainCar>());
        _car = Cars.Count > 0 ? 0 : -1;
        Symbol = train.Symbol;
        _opened = train.Name;
        _name = Named(train.Name);
        (Placing, _savedNote) = (false, null);
        if (!Shown)
            _saved = ConsistFiles.All();
        Shown = true;
    }

    /// yours: the player's train on the track, if they have one (its road numbers and symbol saved with this train, where it's this train);
    /// top and bottom: the room down the screen it's kept within, clear of a panel down its right (covered: FootPanel).
    public void Draw(float2 size, Train? yours, float top, float bottom, float covered)
    {
        var showing = Shown && !Placing;
        if (_panel.Ousted(showing))
            Shown = false;
        if (!_panel.Seen)
            return;
        _panel.Draw("##consist creator", size, top, bottom, covered, showing, (draw, at, k, tall) =>
        {
            float2 P(float x, float y) => at + new float2(x, y) * k;
            var vehicles = VehicleLibrary.All.Where(v => v.Group == _group).ToList();
            _vehicle = Math.Clamp(_vehicle, 0, Math.Max(vehicles.Count - 1, 0));
            _car = Cars.Count == 0 ? -1 : Math.Clamp(_car, 0, Cars.Count - 1);

            Files(draw, P, k, yours);
            if (SidePanel.Cross(draw, P(1910f, 8f), k) && showing)
                Shown = false;

            // (Down from the top: the vehicles as tall as there's room for, the train, and what's done with the whole of it.)
            var (over, under) = (47f, tall - 150f);
            var strip = under + 11f;
            GroupsOf(draw, P(14f, over), P(204f, under), k);
            Vehicles(draw, P(214f, over), P(1475f, under), k, vehicles);
            Picked(draw, at, k, over, under, vehicles);
            Consist(draw, P(14f, strip), P(1906f, strip + 86f), k);

            var foot = tall - 40f;
            Instruments.Figures(draw, 14f * k, P(14f, foot + 6f), Text, Cars.Count == 0 ? "" : Summary());
            bool Key(string id, string words, float x, float wide, bool can, KeyLook look = KeyLook.Plain)
            {
                ImGui.BeginDisabled(!can);
                var pressed = Instruments.Key(draw, $"##{id}", words, P(x, foot), P(x + wide, foot + Column.Tall), k, false, look: look);
                ImGui.EndDisabled();
                return pressed && can;
            }

            if (Key("loadall", "Load all", 780f, 84f, Cars.Any(c => c.Def.Loads)))
                foreach (var car in Cars.Where(c => c.Def.Loads))
                    car.Lading = Fill();
            if (Key("clearall", "Clear", 870f, 68f, Cars.Count > 0))
            {
                Cars.Clear();
                _car = -1;
            }

            // (Ticked, it takes the consist's name till it's given its own.)
            if (Instruments.Tick(draw, "##astrain", "Save as train", _asTrain, P(1030f, foot + 2f), k * 0.93f).Clicked)
            {
                _asTrain = !_asTrain;
                if (_asTrain && SaveAs is null)
                    _trainName = Named(ConsistFiles.Fit(_name.ToString()));
            }

            ImGui.BeginDisabled(!_asTrain);
            Instruments.Box(draw, "##astrainname", _trainName, P(1168f, foot), P(1428f, foot + Column.Tall), k);
            ImGui.EndDisabled();

            var can = Cars.Count > 0 && (!_asTrain || SaveAs is not null);
            if (Key("placecold", "Place on track cold", 1476f, 211f, can, KeyLook.Cold))
                (Placing, Hot) = (true, false);
            if (Key("placehot", "Place on track hot", 1695f, 211f, can, KeyLook.Primary))
                (Placing, Hot) = (true, true);
        });
    }

    /// The groups of vehicles, down the left.
    private void GroupsOf(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        Bevel(draw, min, max, Well, true);
        Scrolled("##groups", min, max, k, (list, from, wide) =>
        {
            var row = 30f * k;
            foreach (var group in VehicleLibrary.Groups)
            {
                ImGui.SetCursorScreenPos(from);
                if (ImGui.InvisibleButton($"##group{group}", new float2(wide, row)) && group != _group)
                    (_group, _vehicle) = (group, 0);
                Instruments.Row(list, from, from + new float2(wide, row), k, group == _group, ImGui.IsItemHovered(), VehicleLibrary.GroupName(group));
                from.Y += row;
            }

            return from.Y;
        });
    }

    /// The vehicles in the group, four across, each its picture over its name, its length and what it weighs empty: a click picks one,
    /// two put it on behind the car picked.
    private void Vehicles(ImDrawListPtr draw, float2 min, float2 max, float k, List<VehicleDef> vehicles)
    {
        const float Wide = 305f, Tall = 157f, Across = 312f, Down = 164f;
        Bevel(draw, min, max, Well, true);
        Scrolled($"##vehicles{_group}", min, max, k, (list, from, _) =>
        {
            for (var i = 0; i < vehicles.Count; i++)
            {
                var (v, a) = (vehicles[i], from + new float2(8f + i % 4 * Across, 8f + i / 4 * Down) * k);
                var b = a + new float2(Wide, Tall) * k;
                if (b.Y < min.Y || a.Y > max.Y)
                    continue;
                ImGui.SetCursorScreenPos(a);
                if (ImGui.InvisibleButton($"##vehicle{v.Id}", b - a))
                    _vehicle = i;
                var hovered = ImGui.IsItemHovered();
                if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    Add(v, behind: true);
                var on = i == _vehicle;
                Bevel(list, a, b, on ? Well : hovered ? RaisedHover : Raised, on);
                if (!_pictured.TryGetValue(v.Id, out var car))
                    _pictured[v.Id] = car = new TrainCar(v);
                var metre = MathF.Min(MathF.Min(272f / (float)v.Length, 13.5f), 96f / VehiclePictures.Tall) * k;
                VehiclePictures.Draw(list, car, new float2(a.X + (Wide * k - (float)v.Length * metre) * 0.5f, a.Y + 107f * k), metre);
                Instruments.Clipped(list, WordFont, 15f * k, a + new float2(13f, 113f) * k, b.X - 8f * k, on ? Accent : Text, v.Name);
                Instruments.Figures(list, 13.5f * k, a + new float2(13f, 133f) * k, TextDim, $"{Units.Length(v.Length)}, {Mass(v.MassEmpty)}");
                if (on)
                    list.AddRect(a, b, Accent, 0f, ImDrawFlags.None, 2f * k);
            }

            return from.Y + (8f + (vehicles.Count + 3) / 4 * Down) * k;
        });
    }

    /// The car picked in the train, down the right, and the picked vehicle put on beside it.
    private void Picked(ImDrawListPtr draw, float2 at, float k, float over, float under, List<VehicleDef> vehicles)
    {
        const float Left = 1485f, Wide = 421f, Tall = 170f;
        var from = at + new float2(Left, over) * k;
        if (_car >= 0)
        {
            var car = Cars[_car];
            // (Its picture's box shorter where there isn't the room for all that's under it.)
            var head = MathF.Min(Tall, MathF.Max(under - over - 250f, 62f));
            var to = from + new float2(Wide, head) * k;
            Bevel(draw, from, to, Well, true);
            draw.AddText(PlateFont, 18f * k * HeadingScale, from + new float2(15f, 9f) * k, Text, $"Car {_car + 1}");
            Instruments.Clipped(draw, WordFont, 14f * k, from + new float2(15f, 31f) * k, to.X - 8f * k, TextDim, car.Def.Name);
            if (head > 110f)
            {
                var metre = MathF.Min(MathF.Min(300f / (float)car.Def.Length, 12.6f), (head - 56f) / 5f) * k;
                VehiclePictures.Draw(draw, car, new float2(to.X - 16f * k - (float)car.Def.Length * metre, to.Y - 9f * k), metre, car.Reversed);
            }

            var page = new Column(draw, from + new float2(0f, head + 12f) * k, Wide * k, k) { Named = 84f };
            ImGui.BeginDisabled(car.Def.Liveries.Count < 2);
            if (page.Drop("Livery", "livery", car.Livery.Name, car.Def.Liveries.Count, i => car.Def.Liveries[i].Name, car.LiveryIndex) is var livery and >= 0)
                car.LiveryIndex = livery;
            ImGui.EndDisabled();
            if (car.Def.Loads)
            {
                var load = page.Keys("Load", "load", new KeyOf("Empty", car.Lading <= 0.0), new KeyOf("Loaded", car.Lading > 0.0));
                if (load == 0)
                    car.Lading = 0.0;
                else if (load == 1 && car.Lading <= 0.0)
                    car.Lading = Fill();
                page.Reading("Lading", string.Create(CultureInfo.InvariantCulture, $"{car.Lading * 100.0:0}%"), Accent);
            }

            if (page.Keys("Way round", "way", new KeyOf("Forward", !car.Reversed), new KeyOf("Reversed", car.Reversed)) is var way and >= 0)
                car.Reversed = way == 1;
            var move = page.Keys("move", new KeyOf("Move ahead", Enabled: _car > 0), new KeyOf("Move back", Enabled: _car < Cars.Count - 1));
            if (move == 0 && _car > 0)
                Move(-1);
            else if (move == 1 && _car < Cars.Count - 1)
                Move(1);
            var copy = page.Keys("copy", new KeyOf("Copy", Enabled: Cars.Count < Train.MostCars), new KeyOf("Remove"));
            if (copy == 0 && Cars.Count < Train.MostCars)
            {
                Cars.Insert(_car + 1, car.Copy());
                (_car, _reveal) = (_car + 1, true);
            }
            else if (copy == 1)
            {
                Cars.RemoveAt(_car);
                _car = Math.Min(_car, Cars.Count - 1);
            }
        }

        var add = new Column(draw, at + new float2(Left, under - 50f) * k, Wide * k, k);
        add.Heading("Add the picked vehicle");
        var can = vehicles.Count > 0 && Cars.Count < Train.MostCars;
        var put = add.Keys("add", new KeyOf(_car < 0 ? "At the front" : $"Ahead of car {_car + 1}", Enabled: can),
            new KeyOf(_car < 0 ? "At the end" : $"Behind car {_car + 1}", Enabled: can, Look: KeyLook.Primary));
        if (put >= 0 && can)
            Add(vehicles[_vehicle], behind: put == 1);
    }

    /// The train, front first at its left, each car its number over its picture; the wheel over it runs along it.
    private void Consist(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        const float Metre = 7.8f, Pad = 7f;
        Bevel(draw, min, max, Well, true);
        ImGui.SetCursorScreenPos(min + new float2(k, k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 6f * k);
        if (ImGui.BeginChild("##consist", max - min - new float2(2f * k, 2f * k), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0f)
                ImGui.SetScrollX(ImGui.GetScrollX() - wheel * 160f * k);
            var (list, x, y) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos().X + 4f * k, min.Y + 5f * k);
            var start = x;
            for (var i = 0; i < Cars.Count; i++)
            {
                var car = Cars[i];
                var (a, b) = (new float2(x, y), new float2(x + ((float)car.Def.Length * Metre + Pad * 2f) * k, y + 72f * k));
                x = b.X;
                if (_reveal && i == _car)
                {
                    var (left, right) = (a.X - min.X, b.X - max.X);
                    if (left < 0f)
                        ImGui.SetScrollX(ImGui.GetScrollX() + left - 8f * k);
                    else if (right > 0f)
                        ImGui.SetScrollX(ImGui.GetScrollX() + right + 8f * k);
                    _reveal = false;
                }

                if (b.X < min.X || a.X > max.X)
                    continue;
                ImGui.SetCursorScreenPos(a);
                if (ImGui.InvisibleButton($"##car{i}", b - a))
                    _car = i;
                if (i == _car)
                    list.AddRect(a, b, Accent, 0f, ImDrawFlags.None, 2f * k);
                else if (ImGui.IsItemHovered())
                    list.AddRectFilled(a, b, Raised);
                Instruments.Figures(list, 13f * k, a + new float2(6f, 3f) * k, i == _car ? Accent : TextDim, (i + 1).ToString(CultureInfo.InvariantCulture));
                VehiclePictures.Draw(list, car, new float2(a.X + Pad * k, b.Y - 5f * k), Metre * k, car.Reversed);
            }

            ImGui.SetCursorScreenPos(new float2(start, y));
            ImGui.Dummy(new float2(MathF.Max(x - start + 4f * k, 1f), 1f));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    /// What's in a box, scrolled where it's longer than that: drawn from its top left, so wide; how far down it reaches.
    private static void Scrolled(string id, float2 min, float2 max, float k, Func<ImDrawListPtr, float2, float, float> inside)
    {
        ImGui.SetCursorScreenPos(min + new float2(k, k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        if (ImGui.BeginChild(id, max - min - new float2(2f * k, 2f * k)))
        {
            var from = ImGui.GetCursorScreenPos();
            var end = inside(ImGui.GetWindowDrawList(), from, ImGui.GetContentRegionAvail().X);
            ImGui.SetCursorScreenPos(new float2(from.X, MathF.Max(end - 1f, from.Y)));
            ImGui.Dummy(new float2(1f, 1f));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    /// The train as made up: its engines and cars and all of them, its length and mass, and its horsepower for each ton (or tonne).
    private string Summary()
    {
        var locos = Cars.Count(c => c.Def.Kind == VehicleKind.Locomotive);
        var mass = Cars.Sum(c => c.Mass);
        var horsepower = Cars.Sum(c => c.Def.Kind == VehicleKind.Locomotive ? c.Def.Power : 0.0) / 745.69987;
        var tons = Units.Imperial ? mass / 907.18474 : mass / 1000.0;
        return string.Create(CultureInfo.InvariantCulture,
            $"{locos} engine{(locos == 1 ? "" : "s")}   {Cars.Count - locos} car{(Cars.Count - locos == 1 ? "" : "s")}   {Units.Length(Cars.Sum(c => c.Def.Length))}   {Mass(mass)}   {horsepower / tons:0.0} hp/{(Units.Imperial ? "ton" : "t")}");
    }

    /// The car picked moved a place along the train (toward its front, -1, or its rear), staying picked.
    private void Move(int way)
    {
        (Cars[_car], Cars[_car + way]) = (Cars[_car + way], Cars[_car]);
        (_car, _reveal) = (_car + way, true);
    }

    /// Along the top: what it is, the saved consist it was opened from, its name, and saving it under that.
    private void Files(ImDrawListPtr draw, Func<float, float, float2> at, float k, Train? yours)
    {
        var type = 21f * k * HeadingScale;
        var title = Canvas.TextSize(PlateFont, type, "Consist Creator");
        draw.AddText(PlateFont, type, at(14f, 24f) - new float2(0f, title.Y * 0.5f), Text, "Consist Creator");
        var x = 14f + title.X / k + 40f;
        void Label(string words)
        {
            Instruments.Words(draw, 14f * k, at(x, 16f), TextDim, words);
            x += Canvas.TextSize(WordFont, 14f * k, words).X / k + 14f;
        }

        Label("Consist");
        ImGui.BeginDisabled(_saved.Count == 0);
        SavedConsist? opened = null;
        Instruments.Drop(draw, "##opentrain", _opened ?? "None", at(x, 10f), at(x + 230f, 38f), k, () =>
        {
            foreach (var train in _saved)
                if (ImGui.Selectable(train.Name, train.Name == _opened))
                    opened = train;
        });
        ImGui.EndDisabled();
        if (opened is not null)
            Open(opened);
        x += 257f;
        Label("Name");
        Instruments.Box(draw, "##trainname", _name, at(x, 10f), at(x + 230f, 38f), k);
        x += 244f;
        var name = ConsistFiles.Fit(_name.ToString());
        ImGui.BeginDisabled(name.Length == 0 || Cars.Count == 0);
        if (Instruments.Key(draw, "##savetrain", "Save consist", at(x, 10f), at(x + 118f, 38f), k, false) && name.Length > 0 && Cars.Count > 0)
        {
            // (The numbers, destinations and symbol the train on the track was given, where it's this train.)
            if (yours is not null && yours.Cars.Select(c => c.Def.Id).SequenceEqual(Cars.Select(c => c.Def.Id)))
            {
                for (var i = 0; i < Cars.Count; i++)
                    (Cars[i].RoadNumber, Cars[i].Destination, Cars[i].Devices) = (yours.Cars[i].RoadNumber, yours.Cars[i].Destination, yours.Cars[i].Devices);
                Symbol = yours.Symbol;
            }

            var why = ConsistFiles.Write(name, Symbol, Cars);
            _savedNote = why is null ? ($"Saved as {name}", false) : (why, true);
            if (why is null)
                _opened = name;
            _saved = ConsistFiles.All();
        }

        ImGui.EndDisabled();
        if (_savedNote is var (text, failed))
            Instruments.Clipped(draw, WordFont, 14f * k, at(x + 134f, 22f), at(1870f, 0f).X, failed ? Stop : TextDim, text);
    }

    /// The vehicle picked put on the train: ahead of the car picked, or behind it (with none picked, at the train's front, or its end).
    private void Add(VehicleDef vehicle, bool behind)
    {
        if (Cars.Count >= Train.MostCars)
            return;
        var at = _car < 0 ? (behind ? Cars.Count : 0) : behind ? _car + 1 : _car;
        Cars.Insert(at, new TrainCar(vehicle));
        (_car, _reveal) = (at, true);
    }

    /// How full a car's loaded: 75 to 100%, at random.
    private static double Fill() => 0.75 + Random.Shared.NextDouble() * 0.25;

    /// A mass as the units set show it: short tons, or tonnes.
    public static string Mass(double kilograms) => Units.Imperial
        ? string.Create(CultureInfo.InvariantCulture, $"{kilograms / 907.18474:0} tons")
        : string.Create(CultureInfo.InvariantCulture, $"{kilograms / 1000.0:0} t");
}
