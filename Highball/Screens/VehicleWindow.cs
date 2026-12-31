using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The vehicle selected in a game (clicked: GameScreen; or in its train's pictures: TrainStrips), what it is and what can be done with
/// it, down the right of the screen. At its head its name, what it is and its picture (VehiclePictures); under that its pages. An
/// engine's: Drive (who's driving its train, control of it taken or let go of to an AI crew, either only standing; the train taken off;
/// with an AI crew on it, the orders given it, CrewOrder: which way, how far, then what; the engine itself, its road number and its
/// train's symbol); Engine (its speed, water and oil on dials, started, stopped and isolated, its power, electrics and breakers); Brakes
/// (its air, its handbrake); Train (every engine started or shut down, the lead unit, every handbrake and retainer, distributed power). A
/// car's: Car (its load, what it is, its air, handbrake and retainer) and Drive. Each is a command (its engines, DP and lead unit its
/// driver's; its cars' handbrakes, loads and tags whoever may work them: Simulation.May; what the player can't do shown but can't be
/// worked). It slides in from the right edge as a vehicle's selected, and out again (still showing the vehicle it showed) as it's let go;
/// it reaches from the menu bar (or the performance card) to the foot of the screen, or the Drive panel's side while
/// that's up under it.
public sealed class VehicleWindow
{
    private const float Wide = SidePanel.Wide, Margin = SidePanel.Margin, Inside = SidePanel.Inside;
    private readonly SidePanel _panel = new();

    /// The vehicle shown (its train, its place), kept while it slides out; and how much of the screen's right it covers.
    private (Train Train, int Car)? _shown;
    public float Covers => _panel.Covers;

    /// The page an engine's on, and a car's.
    private static readonly string[] EnginePages = ["Drive", "Engine", "Brakes", "Train"], CarPages = ["Car", "Drive"];
    private int _enginePage = 1, _carPage;

    /// Drawn for a car of a train (none: slid out), whether the player may work its cars (Simulation.May), drives it, and may take it
    /// off the track; the route's places (for an AI crew's orders); what's done with a command, what's done when it's closed, and the
    /// room down the screen it fills (top to bottom).
    public void Draw(float2 size, Train? train, int car, bool worked, bool driving, bool removable, World.LineData lines, Action<Command> send, Action close,
        float top, float bottom)
    {
        var showing = train is not null && car >= 0 && car < train.Cars.Count;
        if (showing)
            _shown = (train!, car);
        if (!_panel.Update(showing) || _shown is not var (shownTrain, shownCar) || shownCar >= shownTrain.Cars.Count)
            return;
        (train, car) = (shownTrain, shownCar);
        var vehicle = train.Cars[car];
        if (_boxesFor != (train.Id, car))
        {
            _boxesFor = (train.Id, car);
            _boxes.Clear();
        }

        var engine = vehicle.Systems is not null;
        _panel.Draw("##vehicle", size, top, bottom, showing, (draw, at, k, box) =>
        {
            if (Head(draw, at, k, vehicle) && showing)
                close();
            ref var page = ref engine ? ref _enginePage : ref _carPage;
            var pages = engine ? EnginePages : CarPages;
            Plates(draw, at + new float2(0f, 96f) * k, k, pages, ref page);
            var name = pages[page];
            _panel.Page($"##vehicle{name}", at, box, k, 131f, column =>
            {
                if (vehicle.TrucksOff && name == pages[0])
                {
                    ImGui.BeginDisabled(!worked);
                    OffTrack(column, train, car, send);
                    ImGui.EndDisabled();
                }

                if (name == "Drive")
                {
                    Drive(column, train, car, vehicle, worked, driving, removable, lines, send);
                    return;
                }

                ImGui.BeginDisabled(!worked);
                if (vehicle.Systems is not { } systems)
                    Car(column, k, train, car, vehicle, send);
                else if (name == "Engine")
                    Engine(column, k, train, car, vehicle, systems, driving, send);
                else if (name == "Brakes")
                    Brakes(column, k, train, car, vehicle, send);
                else
                    Whole(column, train, car, driving, send);
                ImGui.EndDisabled();
            });
        });
    }

    /// Its head: its name (an engine's its railroad and number), what it is, and its picture, let into the panel; a cross at its corner.
    /// Whether that's clicked.
    private static bool Head(ImDrawListPtr draw, float2 at, float k, TrainCar vehicle)
    {
        var (min, max) = (at + new float2(Margin, Margin) * k, at + new float2(Wide - Margin, 86f) * k);
        Bevel(draw, min, max, Well, true);

        const float Most = 214f, Highest = 58f;
        var metre = MathF.Min(Most / (float)vehicle.Def.Length, Highest / 6.2f) * k;
        var picture = (float)vehicle.Def.Length * metre;
        var pictured = VehiclePictures.Draw(draw, vehicle, new float2(max.X - 14f * k - picture, max.Y - 9f * k), metre);

        var numbered = vehicle.RoadNumber.Length > 0;
        var name = NameOf(vehicle);
        var under = numbered ? $"{vehicle.Def.Name}, {vehicle.Livery.Name}" : vehicle.Livery.Name;
        var room = max.X - min.X - 30f * k - (pictured ? picture + 14f * k : 20f * k);
        // (As large as fits: smaller, then on two lines.)
        var type = 26f * k * HeadingScale;
        var wide = Canvas.TextSize(PlateFont, type, name).X;
        var lines = new List<string> { name };
        if (wide > room)
        {
            type *= MathF.Max(room / wide, 0.6f);
            if (Canvas.TextSize(PlateFont, type, name).X > room + 1f)
            {
                lines = Split(name);
                type = MathF.Min(type, 19f * k * HeadingScale);
                type *= MathF.Min(room / lines.Max(l => Canvas.TextSize(PlateFont, type, l).X), 1f);
            }
        }

        var small = 14f * k;
        var underLines = Canvas.TextSize(WordFont, small, under).X > room && lines.Count == 1 ? Split(under) : [under];
        var step = Canvas.TextSize(PlateFont, type, name).Y;
        var tall = step * lines.Count + 2f * k + Canvas.TextSize(WordFont, small, under).Y * underLines.Count;
        var y = (min.Y + max.Y - tall) * 0.5f;
        draw.PushClipRect(min, new float2(min.X + 16f * k + room, max.Y), true);
        foreach (var line in lines)
        {
            draw.AddText(PlateFont, type, new float2(min.X + 16f * k, y), Text, line);
            y += step;
        }

        y += 2f * k;
        foreach (var line in underLines)
        {
            Instruments.Words(draw, small, new float2(min.X + 16f * k, y), TextDim, line);
            y += Canvas.TextSize(WordFont, small, line).Y;
        }

        draw.PopClipRect();

        return SidePanel.Cross(draw, new float2(max.X, min.Y), k);
    }

    /// A vehicle's name: its railroad's mark and its road number; its kind, where it has none.
    internal static string NameOf(TrainCar vehicle) => vehicle.RoadNumber.Length > 0 ? $"{vehicle.Livery.Mark} {vehicle.RoadNumber}".Trim() : vehicle.Def.Name;

    /// A name on two lines, parted at the space nearest its middle.
    private static List<string> Split(string words)
    {
        var at = Enumerable.Range(0, words.Length).Where(i => words[i] == ' ').OrderBy(i => Math.Abs(i - words.Length / 2)).FirstOrDefault(-1);
        return at < 0 ? [words] : [words[..at], words[(at + 1)..]];
    }

    /// Its pages' names across it, the one it's on filled in the accent; clicked, that page's turned to.
    private static void Plates(ImDrawListPtr draw, float2 at, float k, string[] names, ref int page)
    {
        draw.AddRectFilled(at + new float2(k, 0f), at + new float2(Wide * k - k, 35f * k), Chrome.WithAlpha(1f));
        var gap = 3f * k;
        var each = ((Wide - Margin * 2f) * k + gap) / names.Length;
        for (var i = 0; i < names.Length; i++)
        {
            var (min, max) = (at + new float2(Margin * k + i * each, 4f * k), at + new float2(Margin * k + (i + 1) * each - gap, 35f * k));
            if (Instruments.Tab(draw, $"##page{i}", names[i], min, max, k, page == i))
                page = i;
        }
    }

    // --- Drive. ---

    /// Standing: control of it may change hands, and its AI crew be given an order (Simulation.CrewStopped).
    private static bool Standing(Train train) => train.Velocity.All(v => Math.Abs(v) <= Simulation.CrewStopped);

    /// Said over what can only be done standing.
    private const string StopFirst = "Stop the train first";

    /// Who's driving its train, control of it taken (where nobody is, or an AI crew, and the player may work it) or let go of to an AI
    /// crew, either only while it's standing, and the train taken off the track (its owner's); its AI crew's orders; and what an engine
    /// is (a car's own page has that).
    private void Drive(Column page, Train train, int car, TrainCar vehicle, bool worked, bool driving, bool removable, World.LineData lines, Action<Command> send)
    {
        page.Heading("Driver");
        page.Reading("At the controls", driving ? "You" : train.Driver == Sim.Train.NoDriver ? "Nobody" : train.Ai ? "AI crew"
            : string.Create(CultureInfo.InvariantCulture, $"Player {train.Driver}"));
        var moving = !Standing(train);
        var may = !moving && (driving || train.Driver is Sim.Train.NoDriver or Sim.Train.AiCrew && worked);
        page.Space(4f);
        switch (page.Keys("control", new KeyOf(driving ? "Hand to AI crew" : "Take control", Enabled: may, Look: driving ? KeyLook.Plain : KeyLook.Primary, Tip: moving ? StopFirst : null),
                    new KeyOf("Remove train", Enabled: removable)))
        {
            case 0:
                send(new ControlCommand(train.Id, !driving));
                break;
            case 1:
                send(new RemoveCommand(train.Id));
                break;
        }

        if (train.Ai && worked)
            Orders(page, train, lines, moving, send);
        if (vehicle.Systems is null)
            return;
        ImGui.BeginDisabled(!worked);
        About(page, train, car, vehicle, send);
        ImGui.EndDisabled();
    }

    /// The order being made up for its AI crew: which way, how far (car lengths for so far; the place picked for to a place), then what
    /// (the cars to leave), for the train (its id: begun again for another).
    private (int Train, bool Forward, CrewHow How, int Lengths, int Place, CrewThen Then, int Leave) _order = (-1, true, CrewHow.ToLimit, 10, -1, CrewThen.Wait, 1);

    /// The outbound schedule entry picked to send a train out as (its id; -1, none), for the train it's picked for.
    private (int Train, int Entry) _depart = (-1, -1);

    /// A car length, for so far (metres: 50 feet).
    private const double CarLength = 15.24;

    private static readonly (CrewHow How, string Words)[] Hows =
        [(CrewHow.ToLimit, "Limit"), (CrewHow.Distance, "So far"), (CrewHow.ToPlace, "Place"), (CrewHow.Couple, "Couple"), (CrewHow.Symbol, "Symbol")];
    private static readonly (CrewThen Then, string Words)[] Thens = [(CrewThen.Wait, "Wait"), (CrewThen.Uncouple, "Leave cars"), (CrewThen.TieDown, "Tie down")];

    /// Its AI crew's orders, made up and given (only while it's standing): which way (forward: the way its lead unit faces; and which car
    /// leads that way), how far (to the limit, so many car lengths, to a place on the route, or onto the cars ahead to couple), and then
    /// (wait, leave so many cars from the leading end, or tie it down).
    private void Orders(Column page, Train train, World.LineData lines, bool moving, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        if (_order.Train != train.Id)
            _order = (train.Id, true, CrewHow.ToLimit, 10, -1, CrewThen.Wait, 1);
        page.Heading("Crew orders");
        var underWay = train.Crew.State is CrewState.Running or CrewState.Coupling or CrewState.Stretching;
        page.Reading("Crew", Doing(train.Crew, !moving), underWay || train.Crew.State == CrewState.Stopping ? Accent : null);
        var leading = (_order.Forward ? 1 : -1) * train.LeadFacing > 0 ? 0 : train.Cars.Count - 1;
        page.Reading("Leading car", string.Create(inv, $"{leading + 1} of {train.Cars.Count}{(leading == train.LeadUnit ? ", lead unit" : "")}"));
        page.Space(4f);
        if (page.Keys("Go", "crewway", new KeyOf("Forward", _order.Forward), new KeyOf("Reverse", !_order.Forward)) is var way and >= 0)
            _order.Forward = way == 0;
        if (page.Keys("Until", "crewhow", [.. Hows.Select(h => new KeyOf(h.Words, _order.How == h.How))]) is var how and >= 0)
            _order.How = Hows[how].How;

        var places = Places(lines);
        if (_order.How == CrewHow.Distance)
            _order.Lengths = Math.Clamp(_order.Lengths + page.Step("So far", "crewlengths", string.Create(inv,
                $"{_order.Lengths} car length{(_order.Lengths == 1 ? "" : "s")}, {Units.Length(_order.Lengths * CarLength)}")), 1, 200);
        // (To where its symbol goes: shown, or why it isn't known.)
        var bound = _order.How == CrewHow.Symbol ? Sim.Symbols.Ends(train.Symbol, lines) : null;
        if (bound is not null)
        {
            page.Reading("To", train.Symbol.Length == 0 ? "No symbol" : bound.Out is { } to ? to.Name : bound.OutWhy);
            page.Space(4f);
        }
        else if (_order.How == CrewHow.ToPlace && page.Drop("Place", "crewplace", _order.Place >= 0 && _order.Place < places.Count ? places[_order.Place].Name : "", places.Count, i => places[i].Name, _order.Place)
                 is var place and >= 0)
            _order.Place = place;

        if (page.Keys("Then", "crewthen", [.. Thens.Select(h => new KeyOf(h.Words, _order.Then == h.Then))]) is var then and >= 0)
            _order.Then = Thens[then].Then;
        if (_order.Then == CrewThen.Uncouple)
            _order.Leave = Math.Clamp(_order.Leave + page.Step("Leave", "crewleave", string.Create(inv, $"{_order.Leave} car{(_order.Leave == 1 ? "" : "s")}")),
                1, Math.Max(train.Cars.Count - 1, 1));

        var picked = _order.How == CrewHow.Symbol ? bound?.Out is not null : _order.How != CrewHow.ToPlace || _order.Place >= 0 && _order.Place < places.Count;
        switch (page.Keys("crew", new KeyOf("Give order", Enabled: !moving && picked, Look: KeyLook.Primary, Tip: moving ? StopFirst : null), new KeyOf("Stop", Enabled: underWay)))
        {
            case 0:
                send(new CrewOrderCommand(train.Id, new CrewOrder(_order.Forward, _order.How, _order.Then, _order.Lengths * CarLength,
                    _order.How == CrewHow.ToPlace ? (places[_order.Place].From, places[_order.Place].To) : null, _order.Leave)));
                break;
            case 1:
                send(new CrewOrderCommand(train.Id, new CrewOrder(true, CrewHow.Stop)));
                break;
        }

        // (Sent out as an outbound train on the schedule: its symbol, and its way off the route, the entry's.)
        var outbound = lines.Schedule.Where(e => e.Outbound).OrderBy(e => e.Hour).ToList();
        if (outbound.Count == 0)
            return;
        if (_depart.Train != train.Id)
            _depart = (train.Id, -1);
        page.Heading("Depart");
        var chosen = outbound.FindIndex(e => e.Id == _depart.Entry);
        if (page.Drop("Symbol", "crewdepart", chosen < 0 ? "" : outbound[chosen].Symbol, outbound.Count, i => string.Create(inv,
                $"{outbound[i].Symbol}  {(int)outbound[i].Hour:00}:{(int)Math.Round(outbound[i].Hour % 1.0 * 60.0):00}"), chosen) is var entry and >= 0)
            _depart.Entry = outbound[entry].Id;
        if (page.Keys("depart", new KeyOf("Depart", Enabled: !moving && chosen >= 0, Look: KeyLook.Primary, Tip: moving ? StopFirst : null)) == 0)
            send(new OutboundCommand(train.Id, outbound[chosen].Id));
    }

    /// What an AI crew's doing, in words; standing under way, what's holding it.
    private static string Doing(CrewStatus crew, bool standing) => crew.State switch
    {
        CrewState.Waiting => "Waiting for orders",
        CrewState.Running when standing && crew.HeldBy is { } held => "Held: " + Sentence(HeldText(held)),
        CrewState.Running => "Running",
        CrewState.Coupling => "Coupling",
        CrewState.Stretching => "Stretching",
        CrewState.Stopping => "Stopping",
        CrewState.TiedDown => "Tied down",
        _ => "Done, waiting",
    };

    private static string Sentence(string capitals) => capitals.ToLowerInvariant();

    /// What an AI crew's stopped short of, in words.
    internal static string HeldText(StopKind held) => held switch
    {
        StopKind.Signal => "SIGNAL AT STOP",
        StopKind.Switch => "SWITCH AGAINST IT",
        StopKind.Blocked => "BLOCKED",
        StopKind.Fouled => "TRACK FOULED",
        StopKind.Cars => "CARS AHEAD",
        StopKind.EndOfTrack => "END OF TRACK",
        StopKind.Authority => "END OF AUTHORITY",
        StopKind.WorkZone => "WORK ZONE",
        StopKind.Derail => "DERAIL ON",
        StopKind.Gate => "GATE SHUT",
        StopKind.WorkSign => "MEN AT WORK",
        _ => "TRACK NOT READ IN",
    };

    /// The route's places a crew can be sent to: its stations, sidings, yards and industries, its yard tracks (by yard) and its
    /// industries' spots (by industry), each by name, from one end to the other.
    private static List<(string Name, (double X, double Z) From, (double X, double Z) To)> Places(World.LineData lines)
    {
        var places = new List<(string Name, (double X, double Z) From, (double X, double Z) To)>();
        foreach (var l in lines.Locations)
            if (l.Kind is World.LocationKind.Station or World.LocationKind.Siding or World.LocationKind.Yard)
                places.Add((l.Name, l.At, l.At));
        foreach (var t in lines.YardTracks)
            places.Add(($"{lines.Locations.Find(l => l.Id == t.Yard)?.Name ?? "Yard"} {t.Name}", t.From, t.To));
        foreach (var industry in lines.Industries)
        {
            var tracks = lines.IndustryTracks.Where(t => t.Industry == industry.Id).ToList();
            for (var k = 0; k < tracks.Count; k++)
                places.Add((tracks.Count > 1 ? $"{industry.Name} {k + 1}" : industry.Name, tracks[k].From, tracks[k].To));
        }
        return places;
    }

    // --- What it is. ---

    /// What it is: its livery, its place in the train (and in its consist, an engine's), its length and weight, what it's carrying; and
    /// what's written on it: an engine's road number; the lead unit its train's symbol, any other vehicle its destination.
    private void About(Column page, Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        page.Heading("Vehicle");
        page.Pair(
            left =>
            {
                left.Reading("Place", string.Create(CultureInfo.InvariantCulture, $"{car + 1} of {train.Cars.Count}"));
                left.Reading("Length", Units.Length(vehicle.Def.Length));
                left.Reading("Weight", Units.Mass(vehicle.Mass));
            },
            right =>
            {
                if (RoleOf(train, car) is { Length: > 0 } role)
                    right.Reading("Unit", role);
                if (car != train.LeadUnit && train.Symbol.Length > 0)
                    right.Reading("Train", train.Symbol);
                if (car != train.LeadUnit && vehicle.Commodity.Length > 0)
                    right.Reading("Lading", $"{vehicle.Commodity}, {(vehicle.Lading > 0.5 ? "loaded" : "empty")}");
            });
        page.Reading("Livery", vehicle.Livery.Name);
        page.Space(4f);
        void Write(Tag tag, string text) => send(new TagCommand(train.Id, car, tag, text));
        if (vehicle.Systems is not null)
            Box(page, $"number{train.Id}.{car}", "Road number", vehicle.RoadNumber, text => Write(Tag.RoadNumber, text), vehicle.Livery.Carried);
        if (car == train.LeadUnit)
            Box(page, $"symbol{train.Id}", "Train symbol", train.Symbol, text => Write(Tag.Symbol, text));
        else
            Box(page, $"destination{train.Id}.{car}", "Destination", vehicle.Destination, text => Write(Tag.Destination, text));
    }

    /// Each text box's buffer, by the box (and what it was filled from: what it's written on, as it last was), for the vehicle they're
    /// for (its train's id, its place).
    private readonly Dictionary<string, (string From, ImInputString Buffer)> _boxes = [];
    private (int, int) _boxesFor = (-1, -1);

    /// A text box: filled from what's written now (again when that's changed, by another player, unless it's being typed in), and what's
    /// typed written once it's entered or clicked away from; with a check (a road number's: digits only), what it won't take put back as
    /// it was.
    private void Box(Column page, string id, string name, string written, Action<string> write, Func<string, string?>? check = null)
    {
        if (!_boxes.TryGetValue(id, out var box) || (box.From != written && box.Buffer.ToString() == box.From))
            _boxes[id] = box = (written, new ImInputString(TagCommand.Longest + 1, System.Text.Encoding.UTF8.GetBytes(written)));
        if (!page.Field(name, id, box.Buffer, digits: check is not null))
            return;
        var text = box.Buffer.ToString().Trim();
        if (check is not null && check(text) is var taken)
            text = taken ?? written;
        if (text != written)
            write(text);
        _boxes[id] = (text, new ImInputString(TagCommand.Longest + 1, System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// A vehicle a derail's put off the track: put back on it, standing.
    private static void OffTrack(Column page, Train train, int car, Action<Command> send)
    {
        page.Heading("Off the track");
        var moving = !Standing(train);
        if (page.Keys("putback", new KeyOf("Put it back on the track", Enabled: !moving, Look: KeyLook.Primary, Tip: moving ? StopFirst : null)) == 0)
            send(new PutBackCommand(train.Id, car));
    }

    // --- A car, and any vehicle's brakes. ---

    /// A car's: how full it is, what it is, its air brake, its handbrake and its retainer.
    private void Car(Column page, float k, Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        if (vehicle.Def.Loads)
        {
            page.Heading("Load");
            if (page.Keys("load", new KeyOf("Empty", vehicle.Lading <= 0.0), new KeyOf("Loaded", vehicle.Lading >= 1.0)) is var full and >= 0)
                send(new LadingCommand(train.Id, car, full));
            // (Sent in whole percent, so a drag sends each step once.)
            var lading = page.Slide("Lading", "lading", (float)vehicle.Lading, v => string.Create(CultureInfo.InvariantCulture, $"{v * 100f:0}%"));
            if (MathF.Round(lading * 100f) != MathF.Round((float)vehicle.Lading * 100f))
                send(new LadingCommand(train.Id, car, MathF.Round(lading * 100f) / 100.0));
        }

        About(page, train, car, vehicle, send);
        page.Heading("Brakes");
        Brakes(page, k, train, car, vehicle, send);
        page.Heading("Retainer");
        if (page.Keys("retainer", new KeyOf("Exhaust", vehicle.Retainer == Sim.Retainer.Exhaust), new KeyOf("Low 10 psi", vehicle.Retainer == Sim.Retainer.LowPressure),
                new KeyOf("High 20 psi", vehicle.Retainer == Sim.Retainer.HighPressure)) is var set and >= 0)
            send(new RetainersCommand(train.Id, car, set switch { 0 => Sim.Retainer.Exhaust, 1 => Sim.Retainer.LowPressure, _ => Sim.Retainer.HighPressure }));
    }

    /// Its air brake: the brake pipe at it and its brake cylinder on a dial, and what its control valve's doing; a car's auxiliary and
    /// emergency reservoirs, an engine's main and equalizing reservoirs; and its handbrake.
    private static void Brakes(Column page, float k, Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        const float Dial = 176f;
        string Psi(double psi) => string.Create(CultureInfo.InvariantCulture, $"{psi:0} psi");
        var top = page.Y;
        Instruments.AirDial(ImGui.GetWindowDrawList(), new float2(page.X + Dial * 0.5f * k, top + Dial * 0.5f * k), Dial * k, k, "BP", vehicle.BrakePipe, "BC", vehicle.Cylinder);
        var beside = page.Beside(Dial + 28f, 28f);
        if (vehicle.Systems is null)
        {
            beside.Reading("Auxiliary res.", Psi(vehicle.Auxiliary));
            beside.Reading("Emergency res.", Psi(vehicle.EmergencyReservoir));
        }
        else
        {
            beside.Reading("Main reservoir", Psi(vehicle.MainReservoir));
            beside.Reading("Equalizing res.", Psi(vehicle.Equalizing));
        }

        beside.Reading("Wheels", Units.Temperature(vehicle.WheelTemperature), vehicle.WheelTemperature >= Sim.Train.FadeFrom ? Stop : null);
        var (doing, colour) = vehicle.Valve switch
        {
            BrakeValve.Service => ("Applying", Text),
            BrakeValve.Lap => ("Applied", Text),
            BrakeValve.Emergency => ("Emergency", Stop),
            _ => vehicle.Cylinder > 0.5 ? ("Releasing", Text) : ("Released", Clear),
        };
        beside.Reading("Valve", doing, colour);
        if (vehicle.Systems is null)
            Bleed(beside, train, car, send);
        page.Y = top + (Dial + 28f) * k;
        page.Heading("Handbrake");
        if (page.Keys("handbrake", new KeyOf("Released", !vehicle.Handbrake), new KeyOf("Applied", vehicle.Handbrake)) is var set and >= 0 && set == 1 != vehicle.Handbrake)
            send(new HandbrakesCommand(train.Id, car, set == 1));
    }

    /// A car's bleed rod: pulled, its reservoirs and its brake cylinder are let out till they're empty; again, let go.
    internal static void Bleed(Column page, Train train, int car, Action<Command> send)
    {
        var bleeding = train.Cars[car].BleedLeft > 0.0;
        page.Space(3f);
        if (page.Keys($"bleed{car}", new KeyOf(bleeding ? "Bleeding" : "Bleed air", bleeding)) == 0)
            send(new BleedCommand(train.Id, car, !bleeding));
    }

    // --- An engine. ---

    /// An engine's own: its speed, water and oil on dials; what it's doing, started, stopped, and on line or isolated; its power, its
    /// electrics and its breakers.
    private static void Engine(Column page, float k, Train train, int car, TrainCar vehicle, LocoSystems s, bool driving, Action<Command> send)
    {
        var (inv, def, draw) = (CultureInfo.InvariantCulture, vehicle.Def, ImGui.GetWindowDrawList());
        void Do(LocoAction action) => send(new LocoCommand(train.Id, car, action));

        const float Dial = 156f;
        var apart = (Inside - Dial) * 0.5f;
        float2 Middle(int n) => new(page.X + (Dial * 0.5f + n * apart) * k, page.Y + Dial * 0.5f * k);
        var fastest = def.Engine.NotchRpm[^1];
        var step = fastest > 1400.0 ? 500.0 : 300.0;
        var top = Math.Ceiling(fastest * 1.05 / step) * step;
        Instruments.Dial(draw, Middle(0), Dial * k, k, new Instruments.Scale(0.0, top, step, 3), [new Instruments.Hand(s.Rpm, Accent)], [new Instruments.Zone(fastest * 1.03, top, Stop)],
            "Engine", string.Create(inv, $"{s.Rpm:0}"), "rpm");
        double Degrees(double celsius) => Units.Imperial ? celsius * 1.8 + 32.0 : celsius;
        var water = Units.Imperial ? new Instruments.Scale(80.0, 240.0, 40.0, 4) : new Instruments.Scale(20.0, 120.0, 20.0);
        Instruments.Dial(draw, Middle(1), Dial * k, k, water, [new Instruments.Hand(Degrees(s.Water), Accent)], [new Instruments.Zone(Degrees(s.HotAlarm), water.High, Stop)],
            "Water", string.Create(inv, $"{Degrees(s.Water):0}"), Units.Imperial ? "°F" : "°C", s.Water >= s.HotAlarm ? Stop : null);
        Instruments.Dial(draw, Middle(2), Dial * k, k, new Instruments.Scale(0.0, 120.0, 20.0), [new Instruments.Hand(s.OilPressure, Accent)], [new Instruments.Zone(0.0, def.Cooling.LowOil, Stop)],
            "Oil", string.Create(inv, $"{s.OilPressure:0}"), "psi");
        page.Y += (Dial + 14f) * k;

        // (Its engine and its switches worked only by its driver.)
        ImGui.BeginDisabled(!driving);
        var (words, colour) = s.State switch
        {
            EngineState.Running => ("Running", Clear),
            EngineState.Priming => (string.Create(inv, $"Priming, {s.StateLeft:0} s"), Accent),
            EngineState.Cranking => (string.Create(inv, $"Cranking, {s.StateLeft:0} s"), Accent),
            EngineState.Stopping => ("Shutting down", Accent),
            _ => ("Stopped", Stop),
        };
        var state = 21f * k * HeadingScale;
        draw.AddText(PlateFont, state, new float2(page.X, page.Y + 14f * k - Canvas.TextSize(PlateFont, state, words).Y * 0.5f), colour, words);
        if (page.Beside(Inside * 0.5f + 1.5f, 0f).Keys("isolation", new KeyOf("Isolate", !s.OnLine), new KeyOf("Run", s.OnLine)) is var line and >= 0 && line == 1 != s.OnLine)
            Do(LocoAction.Isolation);
        page.Space(Column.Pitch);
        switch (page.Keys("engine", new KeyOf("Start", Enabled: s.State == EngineState.Stopped, Look: KeyLook.Go), new KeyOf("Stop", Enabled: s.State != EngineState.Stopped)))
        {
            case 0:
                Do(LocoAction.Start);
                break;
            case 1:
                Do(LocoAction.Stop);
                break;
        }

        var hot = vehicle.MotorCutOut || vehicle.MotorTemperature >= def.Motors.MotorLimit - 10.0;
        page.Space(8f);
        page.Pair(
            left =>
            {
                left.Heading("Power");
                left.Reading("Load", string.Create(inv, $"{Math.Abs(vehicle.Load) * 100.0:0}%"));
                if (def.DynamicEffort > 0.0)
                    left.Reading("Dynamic", vehicle.DynamicSetup > 0.0 && vehicle.DynamicSetup < def.Motors.DynamicSetup ? "Setting up"
                        : vehicle.PowerSetup > 0.0 && vehicle.PowerSetup < def.Motors.DynamicSetup ? "Switching to power" : string.Create(inv, $"{vehicle.DynamicLoad * 100.0:0}%"));
                left.Reading(def.Ac ? "Effort" : "Amps", def.Ac ? Units.Imperial ? string.Create(inv, $"{vehicle.Effort / 4448.2216:0} klbs") : string.Create(inv, $"{vehicle.Effort / 1000.0:0} kN")
                    : string.Create(inv, $"{vehicle.Effort / Math.Max(def.ContinuousEffort, 1.0) * def.ContinuousAmps:0} A"), vehicle.Effort > def.ContinuousEffort ? Stop : null);
                left.Reading("Motors", Units.Temperature(vehicle.MotorTemperature), hot ? Stop : null);
                left.Reading("Fuel", Units.Imperial ? string.Create(inv, $"{s.Fuel * 264.172:#,0} gal, {s.FuelShare * 100.0:0}%") : string.Create(inv, $"{s.Fuel * 1000.0:#,0} L, {s.FuelShare * 100.0:0}%"),
                    s.FuelShare < 0.1 ? Stop : null);
                left.Reading("Fans", string.Create(inv, $"{s.FansOn} of {def.Engine.Fans}"));
                left.Reading("Shutters", s.Shutters ? "Open" : "Shut");
                left.Reading("Oil", Units.Temperature(s.Oil));
            },
            right =>
            {
                right.Heading("Electrics");
                right.Reading("Supply", string.Create(inv, $"{s.Volts:0} V, {s.Amps:0} A"));
                right.Reading("Battery", string.Create(inv, $"{s.Charge * 100.0:0}%"));
                right.Reading("Computer", s.ComputerReady ? "Ready" : s.ControlPowered ? "Booting" : "Off", s.ComputerReady ? Clear : TextDim);
                right.Reading("Sand", string.Create(inv, $"{s.SandShare * 100.0:0}%"), s.SandShare <= 0.0 ? Stop : null);
                right.Heading("Breakers");
                switch (right.Keys("breakers", new KeyOf("Battery", s.Battery), new KeyOf("Control", s.ControlBreaker)))
                {
                    case 0:
                        Do(LocoAction.Battery);
                        break;
                    case 1:
                        Do(LocoAction.Control);
                        break;
                }

                switch (right.Keys("breakers2", new KeyOf("Fuel pump", s.FuelPumpBreaker), new KeyOf("Lights", s.LightsBreaker)))
                {
                    case 0:
                        Do(LocoAction.FuelPump);
                        break;
                    case 1:
                        Do(LocoAction.Lights);
                        break;
                }

                if (def.Engine.HepPower > 0.0 && right.Keys("hep", new KeyOf("Head end power", s.Hep)) == 0)
                    Do(LocoAction.Hep);
            });
        ImGui.EndDisabled();
        page.Reading("Fault", FaultsOf(s.Faults) ?? "None", s.Faults == LocoFault.None ? Clear : Stop);
        if (vehicle.MotorCutOut || hot && def.MotorProtection)
            page.Reading("Traction motors", vehicle.MotorCutOut ? "One cut out" : "Power cut back", Stop);
        if (NoticeOf(s.Notice) is { } notice)
            page.Reading("Notice", notice, Stop);
    }

    // --- The train. ---

    /// Its train's: every engine started up or shut down, its air charged, the engine made the lead unit; every handbrake and retainer;
    /// its distributed power. (Its engines, its DP and its lead unit worked only by its driver; its handbrakes and retainers by whoever
    /// may work its cars.)
    private static void Whole(Column page, Train train, int car, bool driving, Action<Command> send)
    {
        void All(LocoAction action) => send(new LocoCommand(train.Id, LocoCommand.AllEngines, action));
        page.Heading("Engines");
        ImGui.BeginDisabled(!driving);
        switch (page.Keys("engines", new KeyOf("Start up all", Look: KeyLook.Go), new KeyOf("Shut down all"), new KeyOf(car == train.LeadUnit ? "Lead unit" : "Make lead unit", car == train.LeadUnit, car != train.LeadUnit)))
        {
            case 0:
                All(LocoAction.StartUp);
                break;
            case 1:
                All(LocoAction.ShutDown);
                break;
            case 2:
                send(new LeadCommand(train.Id, car));
                break;
        }

        switch (page.Keys("auto", new KeyOf("Auto air brakes"), new KeyOf("Auto DP", Enabled: train.Dp.Remotes.Count > 0)))
        {
            case 0:
                All(LocoAction.ChargeAir);
                break;
            case 1:
                send(new DpCommand(train.Id, DpAction.Auto, 0, 0));
                break;
        }

        ImGui.EndDisabled();
        page.Heading("Handbrakes and retainers");
        if (page.Keys("handbrakes", new KeyOf("Set handbrakes"), new KeyOf("Release handbrakes")) is var set and >= 0)
            send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, set == 0));
        if (page.Keys("retainers", new KeyOf("Retainers up"), new KeyOf("Retainers down")) is var up and >= 0)
            send(new RetainersCommand(train.Id, RetainersCommand.AllCars, up == 0 ? Sim.Retainer.HighPressure : Sim.Retainer.Exhaust));
        ImGui.BeginDisabled(!driving);
        if (train.Dp.Remotes.Count > 0)
            Distributed(page, train, send);
        ImGui.EndDisabled();
    }

    private static readonly string[] RemoteThrottle = ["Idle", "1", "2", "3", "4", "5", "6", "7", "8"], RemoteDynamic = ["Off", "1", "2", "3", "4", "5", "6", "7", "8"];

    /// The train's distributed power: its mode (in Independent, the remotes' own throttle and dynamic brake), every remote unlinked, and
    /// each remote set up or not with how its link and its radio path stand and what it's doing.
    private static void Distributed(Column page, Train train, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var dp = train.Dp;
        void Do(DpAction action, int remote = 0, int value = 0) => send(new DpCommand(train.Id, action, remote, value));
        page.Heading("Distributed power");
        if (page.Keys("dpmode", new KeyOf("Synchronous", dp.Mode == DpMode.Synchronous), new KeyOf("Independent", dp.Mode == DpMode.Independent)) is var mode and >= 0)
            Do(DpAction.Mode, value: (int)(mode == 0 ? DpMode.Synchronous : DpMode.Independent));
        if (dp.Mode == DpMode.Independent)
        {
            page.Space(6f);
            var notch = page.Notches("Remote throttle", "dpnotch", dp.RemoteNotch, RemoteThrottle);
            if (notch != dp.RemoteNotch)
                Do(DpAction.RemoteNotch, value: notch);
            var dynamic = page.Notches("Remote dynamic brake", "dpdynamic", dp.RemoteDynamic, RemoteDynamic);
            if (dynamic != dp.RemoteDynamic)
                Do(DpAction.RemoteDynamic, value: dynamic);
        }

        for (var n = 0; n < dp.Remotes.Count; n++)
        {
            var r = dp.Remotes[n];
            var (link, colour) = r.Link switch
            {
                DpLink.Linked when r.CommLost => ("Comm lost", Stop),
                DpLink.Linked when r.Quiet >= DistributedPower.InterruptedAfter => (string.Create(inv, $"Interrupted {r.Quiet:0} s"), Stop),
                DpLink.Linked => (string.Create(inv, $"Linked, {r.RoundTrip:0.0} s"), Clear),
                DpLink.Linking => ("Linking", Approach),
                DpLink.SetUp when r.Failed => ("No answer", Stop),
                DpLink.SetUp => ("Not linked", Text),
                _ => ("Not set up", TextDim),
            };
            var a = r.Applied;
            page.Heading(string.Create(inv, $"Remote {n + 1}, car {r.Group.Head + 1}"));
            page.Reading("Link", link, colour);
            page.Reading("Signal", string.Create(inv, $"{r.Signal * 100.0:0}%, {Units.Distance(r.Distance)}, ") + (r.Sight switch { Sight.Clear => "clear", Sight.Grazing => "grazing", _ => "blocked" }));
            if (r.Link == DpLink.Linked)
                page.Reading("Doing", a.Emergency ? "Emergency" : a.Dynamic > 0.0 ? string.Create(inv, $"Dynamic {a.Dynamic * 100.0:0}%")
                    : a.Notch > 0 ? string.Create(inv, $"Notch {a.Notch}") : "Idle");
            page.Space(4f);
            if (page.Keys($"dpsetup{n}", new KeyOf("Set up", r.Link != DpLink.NotSetUp)) == 0)
                Do(DpAction.SetUp, n);
        }

        page.Space(4f);
        if (page.Keys("unlink", new KeyOf("Unlink all")) == 0)
            Do(DpAction.UnlinkAll);
    }

    /// A vehicle's place in the train's consists: the lead unit, a unit trailing it, a remote's (its first, or trailing it); none for a
    /// car.
    private static string RoleOf(Train train, int car)
    {
        if (car == train.LeadUnit)
            return "Lead unit";
        if (train.Dp.Lead is { } lead && lead.Units.Contains(car))
            return "Trailing";
        for (var k = 0; k < train.Dp.Remotes.Count; k++)
            if (train.Dp.Remotes[k].Group is var g && g.Units.Contains(car))
                return car == g.Head ? $"Remote {k + 1}" : $"Remote {k + 1}, trailing";
        return "";
    }

    /// What a notice says.
    private static string? NoticeOf(LocoNotice notice) => notice switch
    {
        LocoNotice.ControlPowerLost => "Control power lost",
        LocoNotice.FuelPumpOff => "Fuel pump off",
        LocoNotice.NoBattery => "Battery off",
        LocoNotice.NoControlPower => "No control power",
        LocoNotice.ComputerBooting => "Computer booting",
        LocoNotice.NoFuelPump => "Fuel pump out",
        LocoNotice.OnLine => "Isolation at run",
        LocoNotice.OutOfFuel => "Out of fuel",
        LocoNotice.HotEngine => "Hot engine",
        LocoNotice.LowOil => "Low oil pressure",
        LocoNotice.FuelPumpFailed => "Fuel pump failed",
        _ => null,
    };

    /// What's gone wrong with an engine, as its cab's fault display would put it; none if nothing.
    private static string? FaultsOf(LocoFault faults)
    {
        var words = new List<string>(4);
        if (faults.HasFlag(LocoFault.Turbo))
            words.Add("Turbo");
        if (faults.HasFlag(LocoFault.Alternator))
            words.Add("Ground relay");
        if (faults.HasFlag(LocoFault.DynamicBrake))
            words.Add("Dynamic brake");
        if (faults.HasFlag(LocoFault.Fan))
            words.Add("Radiator fan");
        return words.Count == 0 ? null : string.Join(", ", words);
    }
}
