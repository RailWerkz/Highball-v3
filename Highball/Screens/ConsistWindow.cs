using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F2 in a game: the Consist Creator, making up a train. Down its middle the groups of vehicles (Locomotives, then each kind of freight
/// car: VehicleLibrary.Groups); on the left the vehicles in the group picked, Add Above and Add Below under them (or a double click,
/// below) putting the one picked ahead of or behind the car picked in the train (at its front or end with none picked); on the right the
/// train, front first, and under it what's done to the car picked: Remove takes it off, Copy puts another like it behind it, Load loads
/// (75 to 100% full, at random) or empties it, Reversed turns it round (lit while it is), Livery paints it the next of its liveries; and to
/// the whole train: Load All loads every car that takes a load 75 to 100% full (each at random), Clear takes every car off. Over the train,
/// the saved train it was opened from (TrainFiles; None), and the others saved to open in its place. Along the bottom its name and Save
/// As (the train as it's made up here: each car's livery, load and way round; with the road numbers, destinations and symbol of the
/// player's train on the track where that's the same vehicles in the same order), and Place
/// on the track, green when there's a train to place: the window's put away while the track's clicked (the game screen shows where the
/// train would go); once it's placed it stays put away (F2 brings it back), and Delete stops placing and brings it back (Placing). A card as the hardware and performance ones are (their type, headings in the
/// accent), against the screen's left edge, kept below the hardware card and above F1's panel; it slides in from the left as it's shown and back
/// out as it's put away (not to be clicked till it's all the way in).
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
    public void Placed() => (Placing, Shown) = (false, false);

    /// The symbol the train's put on with (the train opened's).
    public string Symbol { get; private set; } = "";

    private int _vehicle, _car = -1;
    private string _group = VehicleLibrary.Groups[0];

    /// The name it's saved under, the saved train it was opened from (or last saved as), the trains saved (read again as it's shown, and
    /// once one's saved), and what came of the last save.
    private ImInputString _name = new(TrainFiles.LongestName + 1, []);
    private string? _opened;
    private List<SavedTrain> _saved = [];
    private (string Text, bool Failed)? _savedNote;

    /// How far in from the left it's slid.
    private readonly RailWerkz.UI.Anim.Slide _slide = new();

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
            _saved = TrainFiles.All();
    }

    /// A saved train made up (its cars, its symbol), in place of the one being made up, and the window shown.
    public void Open(SavedTrain train)
    {
        Cars.Clear();
        Cars.AddRange(train.Cars.Select(c => c.Make()).OfType<TrainCar>());
        _car = Cars.Count > 0 ? 0 : -1;
        Symbol = train.Symbol;
        _opened = train.Name;
        _name = new ImInputString(TrainFiles.LongestName + 1, System.Text.Encoding.UTF8.GetBytes(train.Name));
        (Placing, _savedNote) = (false, null);
        if (!Shown)
            _saved = TrainFiles.All();
        Shown = true;
    }

    /// yours: the player's train on the track, if they have one (its road numbers and symbol saved with this train, where it's this train);
    /// top and bottom: the room down the screen it's kept within (below the hardware card, above F1's panel).
    public void Draw(float2 size, Train? yours, float top, float bottom)
    {
        // (Slid toward in while it's shown and not placing, else toward out; drawn while any of it's in sight.)
        var showing = Shown && !Placing;
        var slid = _slide.Update(showing);
        if (!_slide.Seen)
            return;

        var margin = S(16f);
        var (above, below) = (MathF.Max(top, 0f) + margin, MathF.Min(bottom, size.Y) - margin);
        var (width, height) = (MathF.Min(S(860f), size.X - margin * 2f), MathF.Max(MathF.Min(S(700f), below - above), S(320f)));
        ImGui.SetNextWindowPos(new float2(margin - (width + margin * 2f) * (1f - slid), above), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);
        // (The cards' look: their padding, rounding, edge, surface and type.)
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), S(6f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new float2(S(6f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Stroke.Float4);
        ImGui.PushFont(MonoBold, S(12f));
        // (Not to be clicked while it slides; drawn as it is, not dimmed, all the while.)
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking
            | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | (_slide.Home && showing ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs);
        PopOut.KeepNextIn();
        if (ImGui.Begin("##consist creator", flags))
        {
            if (OverlayCard.Title("Consist Creator") && showing)
                Shown = false;
            var vehicles = VehicleLibrary.All.Where(v => v.Group == _group).ToList();
            _vehicle = Math.Clamp(_vehicle, 0, Math.Max(vehicles.Count - 1, 0));
            _car = Cars.Count == 0 ? -1 : Math.Clamp(_car, 0, Cars.Count - 1);
            var middle = S(150f);
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var pane = (ImGui.GetContentRegionAvail().X - middle - gap * 2f) * 0.5f;
            var row = ImGui.GetFrameHeightWithSpacing();
            var paneHeight = MathF.Max(ImGui.GetContentRegionAvail().Y - row * 5f - ImGui.GetTextLineHeightWithSpacing() - S(8f), row * 3f);

            // (The vehicles in the group picked, and Add.)
            ImGui.BeginGroup();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Accent.Float4, _group.ToUpperInvariant());
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            if (ImGui.BeginChild("##vehicles", new float2(pane, paneHeight), ImGuiChildFlags.Borders))
                for (var k = 0; k < vehicles.Count; k++)
                {
                    var v = vehicles[k];
                    if (ImGui.Selectable($"{v.Name}\n{v.KindName} · {Units.Length(v.Length)} · {Mass(v.MassEmpty)}##vehicle{k}", k == _vehicle))
                        _vehicle = k;
                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        Add(v, below: true);
                }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.BeginDisabled(vehicles.Count == 0);
            var half = new float2((pane - gap) * 0.5f, 0f);
            if (ImGui.Button("Add Above", half))
                Add(vehicles[_vehicle], below: false);
            ImGui.SameLine();
            if (ImGui.Button("Add Below", half))
                Add(vehicles[_vehicle], below: true);
            ImGui.EndDisabled();
            ImGui.EndGroup();

            // (The groups.)
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.Dummy(new float2(0f, ImGui.GetFrameHeight()));
            foreach (var group in VehicleLibrary.Groups)
                if (Segment(group, group == _group, new float2(middle, 0f), Accent) && group != _group)
                    (_group, _vehicle) = (group, 0);
            ImGui.EndGroup();

            // (The saved train it was opened from, over the train, front first; and what's done to the car picked.)
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Accent.Float4, "CONSIST");
            var open = S(190f);
            ImGui.SameLine(pane - open);
            ImGui.SetNextItemWidth(open);
            ImGui.BeginDisabled(_saved.Count == 0);
            if (ImGui.BeginCombo("##opentrain", _opened ?? "None"))
            {
                foreach (var train in _saved)
                    if (ImGui.Selectable(train.Name, train.Name == _opened))
                        Open(train);
                ImGui.EndCombo();
            }

            ImGui.EndDisabled();
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            if (ImGui.BeginChild("##consist", new float2(pane, paneHeight), ImGuiChildFlags.Borders))
                for (var k = 0; k < Cars.Count; k++)
                {
                    var car = Cars[k];
                    var marks = string.Join(" · ", new[] { car.Livery.Name, car.Reversed ? "reversed" : null, car.Def.Loads ? car.Lading > 0.0 ? string.Create(CultureInfo.InvariantCulture, $"loaded {car.Lading * 100.0:0}%") : "empty" : null }.OfType<string>());
                    if (ImGui.Selectable($"{k + 1}. {car.Def.Name}\n{marks}##car{k}", k == _car))
                        _car = k;
                    // (The car just added or moved scrolled into sight, to the list's bottom going down and its top going up.)
                    if (_reveal && k == _car)
                    {
                        var (seenTop, seenBottom) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight());
                        if (ImGui.GetItemRectMin().Y < seenTop)
                            ImGui.SetScrollHereY(0f);
                        else if (ImGui.GetItemRectMax().Y > seenBottom)
                            ImGui.SetScrollHereY(1f);
                        _reveal = false;
                    }
                }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            // (Moving it up or down the train, taking it off, putting another like it behind it; then its load, its way round and its
            // livery.)
            var picked = _car >= 0 ? Cars[_car] : null;
            var arrow = ImGui.GetFrameHeight();
            var wide = new float2((pane - arrow * 2f - gap * 3f) * 0.5f, 0f);
            var button = new float2((pane - gap * 2f) / 3f, 0f);
            ImGui.BeginDisabled(picked is null);
            ImGui.BeginDisabled(_car <= 0);
            if (ImGui.ArrowButton("##carup", ImGuiDir.Up) && _car > 0)
                Move(-1);
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(_car < 0 || _car >= Cars.Count - 1);
            if (ImGui.ArrowButton("##cardown", ImGuiDir.Down) && _car >= 0 && _car < Cars.Count - 1)
                Move(1);
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Remove", wide))
            {
                Cars.RemoveAt(_car);
                _car = Math.Min(_car, Cars.Count - 1);
            }

            ImGui.SameLine();
            if (ImGui.Button("Copy", wide) && picked is not null && Cars.Count < Train.MostCars)
            {
                Cars.Insert(_car + 1, picked.Copy());
                (_car, _reveal) = (_car + 1, true);
            }

            ImGui.BeginDisabled(picked is not { Def.Loads: true });
            if (ImGui.Button(picked is { Lading: > 0.0 } ? "Empty" : "Load", button) && picked is not null)
                picked.Lading = picked.Lading > 0.0 ? 0.0 : Fill();
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (Segment("Reversed", picked is { Reversed: true }, button, Accent) && picked is not null)
                picked.Reversed = !picked.Reversed;
            ImGui.SameLine();
            ImGui.BeginDisabled(picked is null || picked.Def.Liveries.Count < 2);
            if (ImGui.Button("Livery", button) && picked is not null)
                picked.LiveryIndex = (picked.LiveryIndex + 1) % picked.Def.Liveries.Count;
            ImGui.EndDisabled();
            ImGui.EndDisabled();

            // (Every car loaded, each 75 to 100% full; every car taken off.)
            var halfPane = new float2((pane - gap) * 0.5f, 0f);
            ImGui.BeginDisabled(!Cars.Any(c => c.Def.Loads));
            if (ImGui.Button("Load All", halfPane))
                foreach (var car in Cars.Where(c => c.Def.Loads))
                    car.Lading = Fill();
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(Cars.Count == 0);
            if (ImGui.Button("Clear", halfPane))
            {
                Cars.Clear();
                _car = -1;
            }
            ImGui.EndDisabled();
            ImGui.EndGroup();

            // (The whole train; its name and Save As; and putting it on the track, bottom right.)
            ImGui.TextColored(TextDim.Float4, Cars.Count == 0 ? "" : Summary());
            ImGui.SetCursorPosY(ImGui.GetWindowHeight() - ImGui.GetStyle().WindowPadding.Y - ImGui.GetFrameHeight());
            Files(yours);
            var place = S(180f);
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - place * 2f - ImGui.GetStyle().ItemSpacing.X));
            if (Placer("Place on track hot", Clear, place) && Cars.Count > 0)
                (Placing, Hot) = (true, true);
            ImGui.SameLine();
            if (Placer("Place on track cold", Cold, place) && Cars.Count > 0)
                (Placing, Hot) = (true, false);
        }

        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(6);
    }

    /// The train as made up: its engines and cars and all of them, its length and mass, and its horsepower for each ton (or tonne).
    private string Summary()
    {
        var locos = Cars.Count(c => c.Def.Kind == VehicleKind.Locomotive);
        var mass = Cars.Sum(c => c.Mass);
        var horsepower = Cars.Sum(c => c.Def.Kind == VehicleKind.Locomotive ? c.Def.Power : 0.0) / 745.69987;
        var tons = Units.Imperial ? mass / 907.18474 : mass / 1000.0;
        return string.Create(CultureInfo.InvariantCulture,
            $"{locos} locos · {Cars.Count - locos} cars · {Cars.Count} total · {Units.Length(Cars.Sum(c => c.Def.Length))} · {Mass(mass)} · {horsepower / tons:0.0} HP/T");
    }

    /// The car picked moved a place along the train (toward its front, -1, or its rear), staying picked.
    private void Move(int way)
    {
        (Cars[_car], Cars[_car + way]) = (Cars[_car + way], Cars[_car]);
        (_car, _reveal) = (_car + way, true);
    }

    /// Place on track cold's colour.
    private static readonly Rgba Cold = Rgba.Hex(0x5FB0FF);

    /// A place-on-the-track button (hot green, cold blue) in its colour when there's a train to place, red (and doing nothing) when
    /// there isn't.
    private bool Placer(string words, Rgba on, float width)
    {
        var (colour, strength) = Cars.Count > 0 ? (on, 1f) : (Stop, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, colour.WithAlpha(0.2f + 0.15f * strength).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, colour.WithAlpha(0.2f + 0.3f * strength).Float4);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, colour.WithAlpha(0.2f + 0.45f * strength).Float4);
        var clicked = ImGui.Button(words, new float2(width, 0f));
        ImGui.PopStyleColor(3);
        return clicked;
    }

    /// (Its name, and saving it under that.)
    private void Files(Train? yours)
    {
        ImGui.SetNextItemWidth(S(220f));
        ImGui.InputTextWithHint("##trainname"u8, "Name"u8, _name, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine();
        var name = TrainFiles.Fit(_name.ToString());
        ImGui.BeginDisabled(name.Length == 0 || Cars.Count == 0);
        if (ImGui.Button("Save As"))
        {
            // (The numbers, destinations and symbol the train on the track was given, where it's this train.)
            if (yours is not null && yours.Cars.Select(c => c.Def.Id).SequenceEqual(Cars.Select(c => c.Def.Id)))
            {
                for (var i = 0; i < Cars.Count; i++)
                    (Cars[i].RoadNumber, Cars[i].Destination, Cars[i].Devices) = (yours.Cars[i].RoadNumber, yours.Cars[i].Destination, yours.Cars[i].Devices);
                Symbol = yours.Symbol;
            }

            var why = TrainFiles.Write(name, Symbol, Cars);
            _savedNote = why is null ? ($"Saved as {name}", false) : (why, true);
            if (why is null)
                _opened = name;
            _saved = TrainFiles.All();
        }

        ImGui.EndDisabled();
        if (_savedNote is var (text, failed))
        {
            ImGui.SameLine();
            ImGui.TextColored((failed ? Stop : TextDim).Float4, text);
        }
    }

    /// The vehicle picked put on the train: ahead of the car picked, or behind it (with none picked, at the train's front, or its end).
    private void Add(VehicleDef vehicle, bool below)
    {
        if (Cars.Count >= Train.MostCars)
            return;
        var at = _car < 0 ? (below ? Cars.Count : 0) : below ? _car + 1 : _car;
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
