using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The vehicle selected in a game (clicked: GameScreen), what it is and what can be done with it, on a card that looks as the hardware and
/// performance cards do (OverlayCard: their type, sections under bright headings, rows a dim name and a figure). Its name, then: what it is (livery,
/// its place in the train, length, mass). A car: its handbrake, its air brake, and how full it is (a car that carries a load: as it runs,
/// its body bouncing on its springs as it changes). An engine: its train's (every engine started up or shut down, every handbrake set
/// or let off, its distributed power set up, the engine made the lead unit), its engine (started or stopped; its isolation switch), its
/// electrics (battery and breakers, its supply, its computer), its handbrake, its air brake and sand, and its train's distributed power.
/// Each is a command (its engines, DP and lead unit its driver's; its cars' handbrakes, loads and tags whoever may work them: Simulation.May;
/// what the player can't do shown but can't be worked), under who's driving it (control taken, or let go of to an AI crew, either only
/// standing; the train taken off) and, with an AI crew on it, the orders given it (CrewOrder: which way, how far, then what). It slides in from
/// the right edge as a vehicle's selected: in the top right corner, or with the performance card there, in the middle of the room under it (above
/// F1's panel in the bottom right corner), moving smoothly as that changes; and out again
/// (still showing the vehicle it showed) as it's let go, as the F keys' windows do.
public sealed class VehicleWindow
{
    /// How wide what's on it is.
    private static float Inner => S(300f);

    private readonly RailWerkz.UI.Anim.Slide _slide = new();

    /// The vehicle shown (its train, its place), kept while it slides out; how tall the card came out last frame, and how far down it is.
    private (Train Train, int Car)? _shown;
    public float Height { get; private set; }
    private float _y;

    /// Drawn for a car of a train (none: slid out), whether the player may work its cars (Simulation.May), drives it, and may take it
    /// off the track; the route's places (for an AI crew's orders); what's done with a command, what's done when it's closed, and the
    /// room down the screen it's kept within (top and bottom).
    public void Draw(float2 size, Train? train, int car, bool worked, bool driving, bool removable, World.LineData lines, Action<Command> send, Action close,
        float top, float bottom)
    {
        var showing = train is not null && car >= 0 && car < train.Cars.Count;
        if (showing)
            _shown = (train!, car);
        var slid = _slide.Update(showing);
        if (!_slide.Seen || _shown is not var (shownTrain, shownCar) || shownCar >= shownTrain.Cars.Count)
            return;
        (train, car) = (shownTrain, shownCar);
        var vehicle = train.Cars[car];
        if (_boxesFor != (train.Id, car))
        {
            _boxesFor = (train.Id, car);
            _boxes.Clear();
        }
        var (margin, width) = (S(16f), Inner + S(24f));
        var (above, below) = (MathF.Max(top, 0f) + margin, MathF.Min(bottom, size.Y) - margin);
        // (Put straight there while it slides; once it's in, moved smoothly as the room changes.)
        // (Nothing over it (the performance card off): in the top right corner; else in the middle of the room between.)
        var y = top <= 0f ? above : MathF.Max(above, (above + below - Height) * 0.5f);
        _y = _slide.Home && !RailWerkz.UI.Anim.Tween.ReduceMotion ? _y + (y - _y) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 10f)) : y;
        ImGui.SetNextWindowPos(new float2(size.X - margin - width + (width + margin * 2f) * (1f - slid), _y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Stroke.Float4);
        ImGui.PushFont(MonoBold, S(12f));
        // (Not to be clicked while it slides.)
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.AlwaysAutoResize | (_slide.Home && showing ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs);
        PopOut.KeepNextIn();
        if (ImGui.Begin("##vehicle", flags))
        {
            Height = ImGui.GetWindowHeight();
            if (Header(vehicle) && showing)
                close();
            Control(train, worked, driving, removable, send);
            if (train.Ai && worked)
                Orders(train, lines, send);
            ImGui.BeginDisabled(!worked);
            About(train, car, vehicle, send);
            if (vehicle.Systems is { } systems)
                Engine(train, car, vehicle, systems, driving, send);
            else
                Car(train, car, vehicle, send);
            ImGui.EndDisabled();
        }

        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(5);
    }

    /// Who's driving its train, control of it taken (where nobody is, or an AI crew, and the player may work it) or let go of to an AI
    /// crew (AI RECREW), either only while it's standing (greyed, and why, while it moves), and the train taken off the track (its
    /// owner's); why the last of those couldn't be done.
    private void Control(Train train, bool worked, bool driving, bool removable, Action<Command> send)
    {
        Section("CONTROL");
        Reading("DRIVER", driving ? "YOU" : train.Driver == Sim.Train.NoDriver ? "NOBODY" : train.Ai ? "AI CREW"
            : string.Create(CultureInfo.InvariantCulture, $"PLAYER {train.Driver}"), Inner);
        var half = new float2((Inner - S(4f)) * 0.5f, 0f);
        var moving = !Standing(train);
        ImGui.BeginDisabled(moving || !driving && (train.Driver is not (Sim.Train.NoDriver or Sim.Train.AiCrew) || !worked));
        if (ImGui.Button(driving ? "AI RECREW" : "TAKE CONTROL", half))
            send(new ControlCommand(train.Id, !driving));
        ImGui.EndDisabled();
        if (moving && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("STOP THE TRAIN FIRST");
        ImGui.SameLine();
        ImGui.BeginDisabled(!removable);
        if (ImGui.Button("REMOVE TRAIN", half))
            send(new RemoveCommand(train.Id));
        ImGui.EndDisabled();
    }

    /// Standing: control of it may change hands, and its AI crew be given an order (Simulation.CrewStopped).
    private static bool Standing(Train train) => train.Velocity.All(v => Math.Abs(v) <= Simulation.CrewStopped);

    /// The order being made up for its AI crew: which way, how far (car lengths for so far; the place picked for to a place), then what
    /// (the cars to leave), for the train (its id: begun again for another).
    private (int Train, bool Forward, CrewHow How, int Lengths, int Place, CrewThen Then, int Leave) _order = (-1, true, CrewHow.ToLimit, 10, -1, CrewThen.Wait, 1);

    /// The outbound schedule entry picked to send a train out as (its id; -1, none), for the train it's picked for.
    private (int Train, int Entry) _depart = (-1, -1);

    /// A car length, for so far (metres: 50 feet).
    private const double CarLength = 15.24;

    /// Its AI crew's orders, made up and given (only while it's standing): which way (forward: the way its lead unit faces; and which car
    /// leads that way), how far (to the limit, so many car lengths, to a place on the route, or onto the cars ahead to couple), and then
    /// (wait, leave so many cars from the leading end, or tie it down).
    private void Orders(Train train, World.LineData lines, Action<Command> send)
    {
        if (_order.Train != train.Id)
            _order = (train.Id, true, CrewHow.ToLimit, 10, -1, CrewThen.Wait, 1);
        var half = new float2((Inner - S(4f)) * 0.5f, 0f);
        Section("CREW ORDERS");
        var underWay = train.Crew.State is CrewState.Running or CrewState.Coupling or CrewState.Stretching;
        Reading("CREW", Doing(train.Crew, Standing(train)), Inner, underWay || train.Crew.State == CrewState.Stopping ? Accent : null);
        ImGui.BeginDisabled(!underWay);
        if (ImGui.Button("STOP##crewstop", new float2(Inner, 0f)))
            send(new CrewOrderCommand(train.Id, new CrewOrder(true, CrewHow.Stop)));
        ImGui.EndDisabled();
        if (Segment("FORWARD##crewway", _order.Forward, half, Accent))
            _order.Forward = true;
        ImGui.SameLine();
        if (Segment("REVERSE##crewway", !_order.Forward, half, Accent))
            _order.Forward = false;
        var leading = (_order.Forward ? 1 : -1) * train.LeadFacing > 0 ? 0 : train.Cars.Count - 1;
        Reading("LEADING", string.Create(CultureInfo.InvariantCulture, $"CAR {leading + 1} OF {train.Cars.Count}{(leading == train.LeadUnit ? "  LEAD UNIT" : "")}"), Inner);

        var fifth = new float2((Inner - S(16f)) * 0.2f, 0f);
        foreach (var (how, words) in new[] { (CrewHow.ToLimit, "LIMIT"), (CrewHow.Distance, "SO FAR"), (CrewHow.ToPlace, "PLACE"), (CrewHow.Couple, "COUPLE"), (CrewHow.Symbol, "SYMBOL") })
        {
            if (how != CrewHow.ToLimit)
                ImGui.SameLine();
            if (Segment($"{words}##crewhow", _order.How == how, fifth, Accent))
                _order.How = how;
        }

        var places = Places(lines);
        if (_order.How == CrewHow.Distance)
            _order.Lengths = Math.Clamp(_order.Lengths + Stepper("crewlengths", string.Create(CultureInfo.InvariantCulture,
                $"{_order.Lengths} CAR LENGTH{(_order.Lengths == 1 ? "" : "S")}  {Units.Length(_order.Lengths * CarLength).ToUpperInvariant()}"), Inner), 1, 200);
        // (To where its symbol goes: shown, or why it isn't known.)
        var bound = _order.How == CrewHow.Symbol ? Sim.Symbols.Ends(train.Symbol, lines) : null;
        if (bound is not null)
            Reading("TO", train.Symbol.Length == 0 ? "NO SYMBOL" : bound.Out is { } to ? to.Name.ToUpperInvariant() : bound.OutWhy.ToUpperInvariant(), Inner);
        else if (_order.How == CrewHow.ToPlace)
        {
            ImGui.SetNextItemWidth(Inner);
            if (ImGui.BeginCombo("##crewplace", _order.Place >= 0 && _order.Place < places.Count ? places[_order.Place].Name : "PICK A PLACE"))
            {
                for (var k = 0; k < places.Count; k++)
                    if (ImGui.Selectable($"{places[k].Name}##crewplace{k}", k == _order.Place))
                        _order.Place = k;
                ImGui.EndCombo();
            }
        }

        foreach (var (then, words) in new[] { (CrewThen.Wait, "WAIT"), (CrewThen.Uncouple, "LEAVE CARS"), (CrewThen.TieDown, "TIE DOWN") })
        {
            if (then != CrewThen.Wait)
                ImGui.SameLine();
            if (Segment($"{words}##crewthen", _order.Then == then, new float2((Inner - S(8f)) / 3f, 0f), Accent))
                _order.Then = then;
        }

        if (_order.Then == CrewThen.Uncouple)
            _order.Leave = Math.Clamp(_order.Leave + Stepper("crewleave", string.Create(CultureInfo.InvariantCulture,
                $"LEAVE {_order.Leave} CAR{(_order.Leave == 1 ? "" : "S")}"), Inner), 1, Math.Max(train.Cars.Count - 1, 1));

        var picked = _order.How == CrewHow.Symbol ? bound?.Out is not null : _order.How != CrewHow.ToPlace || _order.Place >= 0 && _order.Place < places.Count;
        var moving = !Standing(train);
        ImGui.BeginDisabled(moving || !picked);
        if (ImGui.Button("GIVE ORDER##crew", new float2(Inner, 0f)))
            send(new CrewOrderCommand(train.Id, new CrewOrder(_order.Forward, _order.How, _order.Then, _order.Lengths * CarLength,
                _order.How == CrewHow.ToPlace ? (places[_order.Place].From, places[_order.Place].To) : null, _order.Leave)));
        ImGui.EndDisabled();
        if (moving && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("STOP THE TRAIN FIRST");

        // (Sent out as an outbound train on the schedule: its symbol, and its way off the route, the entry's.)
        var outbound = lines.Schedule.Where(e => e.Outbound).OrderBy(e => e.Hour).ToList();
        if (outbound.Count == 0)
            return;
        if (_depart.Train != train.Id)
            _depart = (train.Id, -1);
        Section("DEPART");
        var chosen = outbound.Find(e => e.Id == _depart.Entry);
        ImGui.SetNextItemWidth(Inner);
        if (ImGui.BeginCombo("##crewdepart", chosen?.Symbol ?? "PICK A SYMBOL"))
        {
            foreach (var e in outbound)
                if (ImGui.Selectable(string.Create(CultureInfo.InvariantCulture, $"{e.Symbol}  {(int)e.Hour:00}:{(int)Math.Round(e.Hour % 1.0 * 60.0):00}##crewdepart{e.Id}"),
                        e.Id == _depart.Entry))
                    _depart.Entry = e.Id;
            ImGui.EndCombo();
        }

        ImGui.BeginDisabled(moving || chosen is null);
        if (ImGui.Button("DEPART##crewdepart", new float2(Inner, 0f)) && chosen is not null)
            send(new OutboundCommand(train.Id, chosen.Id));
        ImGui.EndDisabled();
    }

    /// What an AI crew's doing, in words; standing under way, what's holding it.
    private static string Doing(CrewStatus crew, bool standing) => crew.State switch
    {
        CrewState.Waiting => "WAITING FOR ORDERS",
        CrewState.Running when standing && crew.HeldBy is { } held => "HELD: " + HeldText(held),
        CrewState.Running => "RUNNING",
        CrewState.Coupling => "COUPLING",
        CrewState.Stretching => "STRETCHING",
        CrewState.Stopping => "STOPPING",
        CrewState.TiedDown => "TIED DOWN",
        _ => "DONE, WAITING",
    };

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
        _ => "TRACK NOT READ IN",
    };

    /// The route's places a crew can be sent to: its stations, sidings, yards and industries, its yard tracks (by yard) and its
    /// industries' spots (by industry), each by name, from one end to the other.
    private static List<(string Name, (double X, double Z) From, (double X, double Z) To)> Places(World.LineData lines)
    {
        var places = new List<(string Name, (double X, double Z) From, (double X, double Z) To)>();
        foreach (var l in lines.Locations)
            if (l.Kind is World.LocationKind.Station or World.LocationKind.Siding or World.LocationKind.Yard)
                places.Add((l.Name.ToUpperInvariant(), l.At, l.At));
        foreach (var t in lines.YardTracks)
            places.Add(($"{lines.Locations.Find(l => l.Id == t.Yard)?.Name.ToUpperInvariant() ?? "YARD"} {t.Name.ToUpperInvariant()}", t.From, t.To));
        foreach (var industry in lines.Industries)
        {
            var tracks = lines.IndustryTracks.Where(t => t.Industry == industry.Id).ToList();
            for (var k = 0; k < tracks.Count; k++)
                places.Add((tracks.Count > 1 ? $"{industry.Name.ToUpperInvariant()} {k + 1}" : industry.Name.ToUpperInvariant(), tracks[k].From, tracks[k].To));
        }
        return places;
    }

    /// Its name (its road number before it, where it has one), and a close button at the right. Whether it's closed.
    private static bool Header(TrainCar vehicle) =>
        OverlayCard.Title(vehicle.RoadNumber.Length > 0 ? $"{vehicle.RoadNumber}  {vehicle.Def.Name}" : vehicle.Def.Name);

    /// What it is: its livery, its place in the train (its consist's, an engine's), its length and its mass; and what's written on it:
    /// an engine's road number; the lead unit its train's symbol, any other vehicle its destination.
    private void About(Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        Section("VEHICLE");
        Reading("LIVERY", vehicle.Livery.Name.ToUpperInvariant(), Inner);
        Reading("PLACE", RoleOf(train, car) is { Length: > 0 } role ? role : string.Create(CultureInfo.InvariantCulture, $"CAR {car + 1} OF {train.Cars.Count}"), Inner);
        Reading("LENGTH", Units.Length(vehicle.Def.Length).ToUpperInvariant(), Inner);
        Reading("MASS", Units.Mass(vehicle.Mass).ToUpperInvariant(), Inner);
        void Write(Tag tag, string text) => send(new TagCommand(train.Id, car, tag, text));
        if (vehicle.Systems is not null)
            Box($"number{train.Id}.{car}", "ROAD NUMBER", vehicle.RoadNumber, text => Write(Tag.RoadNumber, text), vehicle.Livery.Carried);
        if (car == train.LeadUnit)
            Box($"symbol{train.Id}", "TRAIN SYMBOL", train.Symbol, text => Write(Tag.Symbol, text));
        else
        {
            if (vehicle.Commodity.Length > 0)
                Reading("LADING", $"{vehicle.Commodity.ToUpperInvariant()}, {(vehicle.Lading > 0.5 ? "LOADED" : "EMPTY")}", Inner);
            Box($"destination{train.Id}.{car}", "DESTINATION", vehicle.Destination, text => Write(Tag.Destination, text));
        }
    }

    /// Each text box's buffer, by the box (and what it was filled from: what it's written on, as it last was), for the vehicle they're
    /// for (its train's id, its place).
    private readonly Dictionary<string, (string From, ImInputString Buffer)> _boxes = [];
    private (int, int) _boxesFor = (-1, -1);

    /// A row with a text box on the right (its name on the left, as a reading's): filled from what's written now (again when that's
    /// changed, by another player, unless it's being typed in), and what's typed written once it's entered or clicked away from; with
    /// a check (a road number's: digits only), what it won't take put back as it was.
    private void Box(string id, string name, string written, Action<string> write, Func<string, string?>? check = null)
    {
        if (!_boxes.TryGetValue(id, out var box) || (box.From != written && box.Buffer.ToString() == box.From))
            _boxes[id] = box = (written, new ImInputString(TagCommand.Longest + 1, System.Text.Encoding.UTF8.GetBytes(written)));
        var label = S(110f);
        LabelRow(name, "", label);
        ImGui.SameLine(0f, 0f);
        ImGui.SetNextItemWidth(Inner - label);
        ImGui.InputText($"##{id}", box.Buffer, ImGuiInputTextFlags.AutoSelectAll | (check is null ? 0 : ImGuiInputTextFlags.CharsDecimal), null, IntPtr.Zero);
        if (!ImGui.IsItemDeactivatedAfterEdit())
            return;
        var text = box.Buffer.ToString().Trim();
        if (check is not null && check(text) is var taken)
            text = taken ?? written;
        if (text != written)
            write(text);
        _boxes[id] = (text, new ImInputString(TagCommand.Longest + 1, System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// A car's: its handbrake, its air brake and retainer, how full it is.
    private static void Car(Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        Handbrake(train, car, vehicle, send);
        AirBrake(vehicle);
        Retainer(train, car, vehicle, send);
        if (!vehicle.Def.Loads)
            return;
        Section("LOAD");
        var half = new float2((Inner - S(4f)) * 0.5f, 0f);
        if (Segment("LOAD##load", vehicle.Lading >= 1.0, half, Accent))
            send(new LadingCommand(train.Id, car, 1.0));
        ImGui.SameLine();
        if (Segment("EMPTY##load", vehicle.Lading <= 0.0, half, Accent))
            send(new LadingCommand(train.Id, car, 0.0));
        // (Sent in whole percent, so a drag sends each step once.)
        var lading = Lever("##lading", "", (float)vehicle.Lading, Inner, v => v <= 0.005f ? "EMPTY" : $"{v * 100f:0}%", Accent);
        if (MathF.Round(lading * 100f) != MathF.Round((float)vehicle.Lading * 100f))
            send(new LadingCommand(train.Id, car, MathF.Round(lading * 100f) / 100.0));
    }

    /// An engine's: its train's, its engine, its electrics, its handbrake, its air brake and sand, and the train's distributed power.
    private static void Engine(Train train, int car, TrainCar vehicle, LocoSystems s, bool driving, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var half = new float2((Inner - S(4f)) * 0.5f, 0f);
        void Do(LocoAction action) => send(new LocoCommand(train.Id, car, action));

        // (Its engines, its DP and its lead unit worked only by its driver; its handbrakes and retainers by whoever may work its cars.)
        Section("TRAIN");
        ImGui.BeginDisabled(!driving);
        if (ImGui.Button("START UP ALL", half))
            send(new LocoCommand(train.Id, LocoCommand.AllEngines, LocoAction.StartUp));
        ImGui.SameLine();
        if (ImGui.Button("SHUT DOWN ALL", half))
            send(new LocoCommand(train.Id, LocoCommand.AllEngines, LocoAction.ShutDown));
        if (ImGui.Button("AUTO AB", new float2(Inner, 0f)))
            send(new LocoCommand(train.Id, LocoCommand.AllEngines, LocoAction.ChargeAir));
        ImGui.EndDisabled();
        if (ImGui.Button("SET HANDBRAKES", half))
            send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, true));
        ImGui.SameLine();
        if (ImGui.Button("RELEASE HANDBRAKES", half))
            send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false));
        if (ImGui.Button("RETAINERS UP", half))
            send(new RetainersCommand(train.Id, RetainersCommand.AllCars, Sim.Retainer.HighPressure));
        ImGui.SameLine();
        if (ImGui.Button("RETAINERS DOWN", half))
            send(new RetainersCommand(train.Id, RetainersCommand.AllCars, Sim.Retainer.Exhaust));
        ImGui.BeginDisabled(!driving);
        ImGui.BeginDisabled(train.Dp.Remotes.Count == 0);
        if (ImGui.Button("AUTO DP", half))
            send(new DpCommand(train.Id, DpAction.Auto, 0, 0));
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(car == train.LeadUnit);
        if (ImGui.Button(car == train.LeadUnit ? "LEAD UNIT" : "MAKE LEAD UNIT", half))
            send(new LeadCommand(train.Id, car));
        ImGui.EndDisabled();

        Section("ENGINE");
        var (words, colour) = s.State switch
        {
            EngineState.Running => ("RUNNING", Clear),
            EngineState.Priming => (string.Create(inv, $"PRIMING  {s.StateLeft:0} S"), Accent),
            EngineState.Cranking => (string.Create(inv, $"CRANKING  {s.StateLeft:0} S"), Accent),
            EngineState.Stopping => ("SHUTTING DOWN", Accent),
            _ => ("STOPPED", Stop),
        };
        if (Pill("engine", words, colour, Inner))
            Do(s.State == EngineState.Stopped ? LocoAction.Start : LocoAction.Stop);
        if (Segment("RUN##isolation", s.OnLine, half, Clear) && !s.OnLine)
            Do(LocoAction.Isolation);
        ImGui.SameLine();
        if (Segment("START / STOP##isolation", !s.OnLine, half, Accent) && s.OnLine)
            Do(LocoAction.Isolation);
        Reading("SPEED", s.State == EngineState.Stopped ? "—" : string.Create(inv, $"{s.Rpm:0} RPM"), Inner);
        Reading("LOAD", string.Create(inv, $"{Math.Abs(vehicle.Load) * 100.0:0}%"), Inner);
        var def = vehicle.Def;
        if (def.DynamicEffort > 0.0)
            Reading("DYNAMIC", vehicle.DynamicSetup > 0.0 && vehicle.DynamicSetup < vehicle.Def.Motors.DynamicSetup ? "SETTING UP"
                : vehicle.PowerSetup > 0.0 && vehicle.PowerSetup < vehicle.Def.Motors.DynamicSetup ? "SWITCHING TO POWER"
                : string.Create(inv, $"{vehicle.DynamicLoad * 100.0:0}%"), Inner);
        Reading(def.Ac ? "EFFORT" : "AMPS", def.Ac ? Units.Imperial ? string.Create(inv, $"{vehicle.Effort / 4448.2216:0} KLBS") : string.Create(inv, $"{vehicle.Effort / 1000.0:0} KN")
            : string.Create(inv, $"{vehicle.Effort / Math.Max(def.ContinuousEffort, 1.0) * def.ContinuousAmps:0} A"), Inner, vehicle.Effort > def.ContinuousEffort ? Stop : null);
        var hot = vehicle.MotorCutOut || vehicle.MotorTemperature >= vehicle.Def.Motors.MotorLimit - 10.0;
        Reading("MOTORS", Units.Temperature(vehicle.MotorTemperature).ToUpperInvariant() + (vehicle.MotorCutOut ? "  ONE CUT OUT" : hot && def.MotorProtection ? "  POWER CUT BACK" : ""),
            Inner, hot ? Stop : null);
        Reading("FUEL", Units.Imperial ? string.Create(inv, $"{s.Fuel * 264.172:#,0} GAL  {s.FuelShare * 100.0:0}%")
            : string.Create(inv, $"{s.Fuel * 1000.0:#,0} L  {s.FuelShare * 100.0:0}%"), Inner, s.FuelShare < 0.1 ? Stop : null);
        Reading("WATER", Units.Temperature(s.Water).ToUpperInvariant() + string.Create(inv, $"  FANS {s.FansOn} OF {def.Engine.Fans}")
            + (s.Shutters ? "" : "  SHUTTERS SHUT"), Inner, s.Water >= s.HotAlarm ? Stop : null);
        Reading("OIL", Units.Temperature(s.Oil).ToUpperInvariant() + string.Create(inv, $"  {s.OilPressure:0} PSI"), Inner);
        if (FaultsOf(s.Faults) is { } faults)
            Reading("FAULT", faults, Inner, Stop);
        if (NoticeOf(s.Notice) is { } notice)
            Reading("NOTICE", notice, Inner, Stop);

        Section("ELECTRICS");
        var switches = new[] { ("BATTERY", s.Battery, LocoAction.Battery), ("CONTROL", s.ControlBreaker, LocoAction.Control),
            ("FUEL PUMP", s.FuelPumpBreaker, LocoAction.FuelPump), ("LIGHTS", s.LightsBreaker, LocoAction.Lights) };
        for (var k = 0; k < switches.Length; k++)
        {
            var (label, on, action) = switches[k];
            if (k % 2 == 1)
                ImGui.SameLine();
            if (Segment($"{label}##{action}", on, half, Clear))
                Do(action);
        }

        if (def.Engine.HepPower > 0.0 && Segment("HEAD END POWER##hep", s.Hep, new float2(Inner, 0f), Clear))
            Do(LocoAction.Hep);

        Reading("SUPPLY", string.Create(inv, $"{s.Volts:0} V  {s.Amps:0} A  {s.Charge * 100.0:0}%"), Inner);
        Reading("COMPUTER", s.ComputerReady ? "READY" : s.ControlPowered ? "BOOTING" : "OFF", Inner, s.ComputerReady ? null : TextDim);
        ImGui.EndDisabled();

        Handbrake(train, car, vehicle, send);
        AirBrake(vehicle);
        Reading("SAND", string.Create(inv, $"{s.SandShare * 100.0:0}%"), Inner, s.SandShare <= 0.0 ? Stop : null);
        ImGui.BeginDisabled(!driving);
        if (train.Dp.Remotes.Count > 0)
            Distributed(train, send);
        ImGui.EndDisabled();
    }

    /// Its handbrake: applied (red) or released (green), clicked to change.
    private static void Handbrake(Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        Section("HANDBRAKE");
        if (Pill("handbrake", vehicle.Handbrake ? "APPLIED" : "RELEASED", vehicle.Handbrake ? Stop : Clear, Inner))
            send(new HandbrakesCommand(train.Id, car, !vehicle.Handbrake));
    }

    /// Its air brake: the brake pipe at it (BP), its brake cylinder (BC) and what its control valve's doing; a car's auxiliary and
    /// emergency reservoirs, an engine's main and equalizing reservoirs.
    private static void AirBrake(TrainCar vehicle)
    {
        var inv = CultureInfo.InvariantCulture;
        Section("AIR BRAKE");
        Reading("BP", string.Create(inv, $"{vehicle.BrakePipe:0} PSI"), Inner);
        Reading("BC", string.Create(inv, $"{vehicle.Cylinder:0} PSI"), Inner);
        if (vehicle.Systems is null)
            Reading("RESERVOIRS", string.Create(inv, $"AUX {vehicle.Auxiliary:0}  EMERG {vehicle.EmergencyReservoir:0} PSI"), Inner);
        else
            Reading("RESERVOIRS", string.Create(inv, $"MAIN {vehicle.MainReservoir:0}  EQ {vehicle.Equalizing:0} PSI"), Inner);
        Reading("WHEELS", Units.Temperature(vehicle.WheelTemperature).ToUpperInvariant(), Inner, vehicle.WheelTemperature >= Train.FadeFrom ? Stop : null);
        Reading("VALVE", vehicle.Valve switch
        {
            BrakeValve.Service => "APPLYING",
            BrakeValve.Lap => "APPLIED",
            BrakeValve.Emergency => "EMERGENCY",
            _ => vehicle.Cylinder > 0.5 ? "RELEASING" : "RELEASED",
        }, Inner, vehicle.Valve == BrakeValve.Emergency ? Stop : null);
    }

    /// A car's retainer: exhaust, low pressure (holds 10 psi on release) or high pressure (20).
    private static void Retainer(Train train, int car, TrainCar vehicle, Action<Command> send)
    {
        Section("RETAINER");
        var third = new float2((Inner - S(8f)) / 3f, 0f);
        foreach (var (label, setting) in new[] { ("EXHAUST", Sim.Retainer.Exhaust), ("LOW 10", Sim.Retainer.LowPressure), ("HIGH 20", Sim.Retainer.HighPressure) })
        {
            if (setting != Sim.Retainer.Exhaust)
                ImGui.SameLine();
            if (Segment($"{label}##retainer", vehicle.Retainer == setting, third, Accent))
                send(new RetainersCommand(train.Id, car, setting));
        }
    }

    /// The train's distributed power: its mode (in Independent, the remotes' own throttle and dynamic brake), every remote unlinked, and
    /// each remote set up or not with how its link and its radio path stand and what it's doing.
    private static void Distributed(Train train, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var dp = train.Dp;
        void Do(DpAction action, int remote = 0, int value = 0) => send(new DpCommand(train.Id, action, remote, value));
        Section("DISTRIBUTED POWER");
        var third = new float2((Inner - S(8f)) / 3f, 0f);
        if (Segment("SYNC##dpmode", dp.Mode == DpMode.Synchronous, third, Accent))
            Do(DpAction.Mode, value: (int)DpMode.Synchronous);
        ImGui.SameLine();
        if (Segment("INDEPENDENT##dpmode", dp.Mode == DpMode.Independent, third, Accent))
            Do(DpAction.Mode, value: (int)DpMode.Independent);
        ImGui.SameLine();
        if (ImGui.Button("UNLINK ALL", third))
            Do(DpAction.UnlinkAll);
        if (dp.Mode == DpMode.Independent)
        {
            var notch = Notches("##dpnotch", "REMOTE THROTTLE", dp.RemoteNotch, TrainControls.Notches, Inner, n => n == 0 ? "IDLE" : $"NOTCH {n}", Accent);
            if (notch != dp.RemoteNotch)
                Do(DpAction.RemoteNotch, value: notch);
            var dynamic = Notches("##dpdynamic", "REMOTE DYNAMIC", dp.RemoteDynamic, TrainControls.Notches, Inner, n => n == 0 ? "OFF" : $"NOTCH {n}", Accent);
            if (dynamic != dp.RemoteDynamic)
                Do(DpAction.RemoteDynamic, value: dynamic);
        }

        for (var k = 0; k < dp.Remotes.Count; k++)
        {
            var r = dp.Remotes[k];
            ImGui.Dummy(new float2(0f, S(2f)));
            if (Segment(string.Create(inv, $"REMOTE {k + 1}  ·  CAR {r.Group.Head + 1}##dpsetup{k}"), r.Link != DpLink.NotSetUp, new float2(Inner, 0f), Accent))
                Do(DpAction.SetUp, k);
            var (link, bad) = r.Link switch
            {
                DpLink.Linked when r.CommLost => ("COMM LOST", true),
                DpLink.Linked when r.Quiet >= DistributedPower.InterruptedAfter => (string.Create(inv, $"INTERRUPTED {r.Quiet:0} S"), true),
                DpLink.Linked => (string.Create(inv, $"LINKED  {r.RoundTrip:0.0} S"), false),
                DpLink.Linking => ("LINKING", false),
                DpLink.SetUp when r.Failed => ("NO ANSWER", true),
                DpLink.SetUp => ("NOT LINKED", false),
                _ => ("NOT SET UP", false),
            };
            Reading("LINK", link, Inner, bad ? Stop : null);
            Reading("SIGNAL", string.Create(inv, $"{r.Signal * 100.0:0}%  {Units.Distance(r.Distance).ToUpperInvariant()}  ")
                + (r.Sight switch { Sight.Clear => "CLEAR", Sight.Grazing => "GRAZING", _ => "BLOCKED" }), Inner);
            if (r.Link == DpLink.Linked)
            {
                var a = r.Applied;
                Reading("DOING", a.Emergency ? "EMERGENCY" : a.Dynamic > 0.0 ? string.Create(inv, $"DYNAMIC {a.Dynamic * 100.0:0}%")
                    : a.Notch > 0 ? string.Create(inv, $"NOTCH {a.Notch}") : "IDLE", Inner);
            }
        }
    }

    /// A vehicle's place in the train's consists: the lead unit, a unit trailing it, a remote's (its first, or trailing it); none for a
    /// car.
    private static string RoleOf(Train train, int car)
    {
        if (car == train.LeadUnit)
            return "LEAD UNIT";
        if (train.Dp.Lead is { } lead && lead.Units.Contains(car))
            return "TRAILING";
        for (var k = 0; k < train.Dp.Remotes.Count; k++)
            if (train.Dp.Remotes[k].Group is var g && g.Units.Contains(car))
                return car == g.Head ? $"REMOTE {k + 1}" : $"REMOTE {k + 1}, TRAILING";
        return "";
    }

    /// What a notice says.
    private static string? NoticeOf(LocoNotice notice) => notice switch
    {
        LocoNotice.ControlPowerLost => "CONTROL POWER LOST",
        LocoNotice.FuelPumpOff => "FUEL PUMP OFF",
        LocoNotice.NoBattery => "BATTERY OFF",
        LocoNotice.NoControlPower => "NO CONTROL POWER",
        LocoNotice.ComputerBooting => "COMPUTER BOOTING",
        LocoNotice.NoFuelPump => "FUEL PUMP OUT",
        LocoNotice.OnLine => "ISOLATION AT RUN",
        LocoNotice.OutOfFuel => "OUT OF FUEL",
        LocoNotice.HotEngine => "HOT ENGINE",
        LocoNotice.LowOil => "LOW OIL PRESSURE",
        LocoNotice.FuelPumpFailed => "FUEL PUMP FAILED",
        _ => null,
    };

    /// What's gone wrong with an engine, as its cab's fault display would put it; none if nothing.
    private static string? FaultsOf(LocoFault faults)
    {
        var words = new List<string>(4);
        if (faults.HasFlag(LocoFault.Turbo))
            words.Add("TURBO");
        if (faults.HasFlag(LocoFault.Alternator))
            words.Add("GROUND RELAY");
        if (faults.HasFlag(LocoFault.DynamicBrake))
            words.Add("DYNAMIC BRAKE");
        if (faults.HasFlag(LocoFault.Fan))
            words.Add("RADIATOR FAN");
        return words.Count == 0 ? null : string.Join("  ", words);
    }
}
