using Highball.Sim;

namespace Highball.Input;

/// The engine worked by a unit's own switches and breakers: its train, which car it is, its systems, and where its commands go.
public readonly record struct CabUnit(Train Train, int Car, LocoSystems Unit, Action<Command> Send);

/// What driving works on this frame: the player's controls for the train they drive (sent as they change), the unit whose own switches
/// they're working (the cab ridden in, else the lead unit), and what the cab's buttons reach that isn't a control (the alerter, the
/// distance counter).
public sealed class Drive
{
    public required TrainControls Controls { get; init; }
    public CabUnit? Unit { get; init; }
    public Action? Acknowledge { get; init; }
    public Action? CounterPress { get; init; }
    public Action? CounterSwitch { get; init; }
    public Action<int>? PtcPress { get; init; }
}

/// How each of the train's controls is worked, said once: the cab's levers (as they're moved by hand), the Drive panel's widgets and the
/// keys all set them through here, so each way in works a control exactly as the others do. A control's place is as the cab's stand
/// has it: the throttle idle or a notch; the dynamic brake off, set up (not braking), or a notch; the reverser reverse, neutral or
/// forward (only as its interlock lets it); the automatic brake released, a reduction from its minimum to full service, or in
/// emergency; the independent from released to full; the headlights off, dim, medium or bright.
public static class Driving
{
    /// The dynamic brake set up and not yet braking (its handle in set-up).
    public const double DynamicSetUp = 1e-4;

    /// The automatic brake's least service reduction (its handle at MIN).
    public const double AutoMinimum = AirBrake.Released + 0.001;

    /// How fast a held key moves the automatic brake through its service range, and the independent through its whole way (a share a
    /// second).
    private const double AutoRate = 0.3, IndependentRate = 0.5;

    // The throttle.

    public static void Throttle(TrainControls c, int notch) => c.SetNotch(Math.Clamp(notch, 0, TrainControls.Notches));

    // The dynamic brake, by its handle's place: 0 off, 1 set up, then 2 to 9 its notches 1 to 8.

    public const int DynamicPlaces = TrainControls.Notches + 2;

    public static int DynamicPlace(TrainControls c) =>
        c.Dynamic <= 0.0 ? 0 : c.Dynamic <= DynamicSetUp ? 1 : 1 + (int)Math.Round(c.Dynamic * TrainControls.Notches);

    public static void Dynamic(TrainControls c, int place)
    {
        place = Math.Clamp(place, 0, DynamicPlaces - 1);
        c.SetDynamic(place == 0 ? 0.0 : place == 1 ? DynamicSetUp : (place - 1) / (double)TrainControls.Notches);
    }

    // The reverser: -1 reverse, 0 neutral, 1 forward.

    public static void Reverser(TrainControls c, int way) => c.SetReverser(Math.Clamp(way, -1, 1));

    // The automatic brake: its service reduction as a share from its minimum (0) to full service (1); released; or emergency.

    /// How far into its service range it's set (0 at its minimum reduction, 1 at full service); none released or in emergency.
    public static double? Service(TrainControls c) => c.Emergency || c.Automatic <= AirBrake.Released ? null
        : Math.Clamp((c.Automatic - AutoMinimum) / (1.0 - AutoMinimum), 0.0, 1.0);

    public static void Release(TrainControls c) => (c.Automatic, c.Emergency) = (0.0, false);

    public static void ServiceAt(TrainControls c, double share) =>
        (c.Automatic, c.Emergency) = (AutoMinimum + (1.0 - AutoMinimum) * Math.Clamp(share, 0.0, 1.0), false);

    public static void Emergency(TrainControls c) => (c.Automatic, c.Emergency) = (1.0, true);

    // The independent: 0 released to 1 full.

    public static void Independent(TrainControls c, double share) => c.Independent = Math.Clamp(share, 0.0, 1.0);

    // The headlights, stepped through their places.

    public static readonly Headlight[] LampPlaces = [Headlight.Off, Headlight.Dim, Headlight.Medium, Headlight.Bright];

    public static Headlight StepLamp(Headlight at, int direction) =>
        LampPlaces[Math.Clamp(Array.IndexOf(LampPlaces, at) + direction, 0, LampPlaces.Length - 1)];

    // A unit's own switches and breakers, each sent to it as a command (its systems are the host's).

    /// The MU headlight setup knob's places, as it turns.
    public static readonly MuLights[] MuKnob = [MuLights.TrailLongHood, MuLights.TrailShortHood, MuLights.SingleOrMiddle, MuLights.LeadShortHood, MuLights.LeadLongHood];

    /// A breaker (Control, FuelPump) put in or out.
    public static void Breaker(CabUnit cab, LocoAction breaker, bool on)
    {
        var now = breaker == LocoAction.Control ? cab.Unit.ControlBreaker : cab.Unit.FuelPumpBreaker;
        if (on != now)
            cab.Send(new LocoCommand(cab.Train.Id, cab.Car, breaker));
    }

    /// A switch put to a place (on 1, off 0; the engine control's and the MU knob's own places).
    public static void Switch(CabUnit cab, LocoSwitch s, int position)
    {
        if (position != cab.Unit.SwitchAt(s))
            cab.Send(new SwitchCommand(cab.Train.Id, cab.Car, s, position));
    }

    /// The MU knob turned to a place of its (MuKnob's).
    public static void MuKnobTo(CabUnit cab, int place) => Switch(cab, LocoSwitch.MuLights, (int)MuKnob[Math.Clamp(place, 0, MuKnob.Length - 1)]);

    public static int MuKnobPlace(LocoSystems unit) => Math.Max(Array.IndexOf(MuKnob, unit.MuLights), 0);

    /// The engine started: only with its engine control switch at start.
    public static void EngineStart(CabUnit cab)
    {
        if (cab.Unit.SwitchAt(LocoSwitch.EngineControl) == (byte)EngineControl.Start)
            cab.Send(new LocoCommand(cab.Train.Id, cab.Car, LocoAction.Start));
    }

    public static void FuelTrip(CabUnit cab) => cab.Send(new LocoCommand(cab.Train.Id, cab.Car, LocoAction.Stop));

    // The keys: each driving bind (Bindings) and what it does, once as it's pressed (or repeats), or each frame it's held.

    /// Every handbrake in the driven train set or let off (as the vehicle card's Set and Release handbrakes do).
    private static void Handbrakes(Drive d, bool on)
    {
        if (d.Unit is { } u)
            u.Send(new HandbrakesCommand(u.Train.Id, HandbrakesCommand.AllCars, on));
    }

    private static readonly Dictionary<string, Action<Drive>> Pressed = new()
    {
        ["Throttle.Increase"] = d => Throttle(d.Controls, d.Controls.Notch + 1),
        ["Throttle.Decrease"] = d => Throttle(d.Controls, d.Controls.Notch - 1),
        ["Throttle.Idle"] = d => Throttle(d.Controls, 0),
        ["Dynamic.SetUp"] = d => Dynamic(d.Controls, Math.Max(DynamicPlace(d.Controls), 1)),
        ["Dynamic.Increase"] = d => Dynamic(d.Controls, DynamicPlace(d.Controls) + 1),
        ["Dynamic.Decrease"] = d => Dynamic(d.Controls, DynamicPlace(d.Controls) - 1),
        ["Dynamic.Off"] = d => Dynamic(d.Controls, 0),
        ["Reverser.Forward"] = d => Reverser(d.Controls, 1),
        ["Reverser.Neutral"] = d => Reverser(d.Controls, 0),
        ["Reverser.Reverse"] = d => Reverser(d.Controls, -1),
        ["Automatic.Release"] = d => Release(d.Controls),
        ["Automatic.FullService"] = d => ServiceAt(d.Controls, 1.0),
        ["Automatic.Emergency"] = d => Emergency(d.Controls),
        ["Handbrakes.Apply"] = d => Handbrakes(d, true),
        ["Handbrakes.Release"] = d => Handbrakes(d, false),
        ["Bell"] = d => d.Controls.Bell = !d.Controls.Bell,
        ["Alerter.Acknowledge"] = d => d.Acknowledge?.Invoke(),
        ["Sand"] = d => d.Controls.Sand = !d.Controls.Sand,
        ["LeadSand"] = d => d.Controls.LeadSand = !d.Controls.LeadSand,
        ["Front.Up"] = d => d.Controls.Front = StepLamp(d.Controls.Front, 1),
        ["Front.Down"] = d => d.Controls.Front = StepLamp(d.Controls.Front, -1),
        ["Rear.Up"] = d => d.Controls.Rear = StepLamp(d.Controls.Rear, 1),
        ["Rear.Down"] = d => d.Controls.Rear = StepLamp(d.Controls.Rear, -1),
        ["Ditch"] = d => d.Controls.Ditch = !d.Controls.Ditch,
        ["Unit.EngineRun"] = d => Toggle(d, LocoSwitch.EngineRun),
        ["Unit.GenField"] = d => Toggle(d, LocoSwitch.GenField),
        ["Unit.DynamicBrake"] = d => Toggle(d, LocoSwitch.DynamicBrake),
        ["Unit.Control"] = d => { if (d.Unit is { } u) Breaker(u, LocoAction.Control, !u.Unit.ControlBreaker); },
        ["Unit.FuelPump"] = d => { if (d.Unit is { } u) Breaker(u, LocoAction.FuelPump, !u.Unit.FuelPumpBreaker); },
        ["Unit.EngineControl.Up"] = d => StepEngineControl(d, 1),
        ["Unit.EngineControl.Down"] = d => StepEngineControl(d, -1),
        ["Unit.EngineStart"] = d => { if (d.Unit is { } u) EngineStart(u); },
        ["Unit.FuelTrip"] = d => { if (d.Unit is { } u) FuelTrip(u); },
        ["Unit.MuHeadlights.Up"] = d => { if (d.Unit is { } u) MuKnobTo(u, MuKnobPlace(u.Unit) + 1); },
        ["Unit.MuHeadlights.Down"] = d => { if (d.Unit is { } u) MuKnobTo(u, MuKnobPlace(u.Unit) - 1); },
        ["Ifd.F1"] = d => d.CounterPress?.Invoke(),
        ["Ifd.1"] = d => d.CounterSwitch?.Invoke(),
        ["Ptc.1"] = d => d.PtcPress?.Invoke(1),
        ["Ptc.2"] = d => d.PtcPress?.Invoke(2),
        ["Ptc.3"] = d => d.PtcPress?.Invoke(3),
        ["Ptc.4"] = d => d.PtcPress?.Invoke(4),
        ["Ptc.5"] = d => d.PtcPress?.Invoke(5),
        ["Ptc.6"] = d => d.PtcPress?.Invoke(6),
        ["Ptc.7"] = d => d.PtcPress?.Invoke(7),
        ["Ptc.8"] = d => d.PtcPress?.Invoke(8),
        ["Ptc.Dim"] = d => d.PtcPress?.Invoke(0),
    };

    /// A driving bind's press done, however it came (a key, or the cab's button that does the same).
    public static void Do(string id, Drive d)
    {
        if (Pressed.TryGetValue(id, out var act))
            act(d);
    }

    private static void Toggle(Drive d, LocoSwitch s)
    {
        if (d.Unit is { } u)
            Switch(u, s, u.Unit.In(s) ? 0 : 1);
    }

    private static void StepEngineControl(Drive d, int direction)
    {
        if (d.Unit is { } u)
            Switch(u, LocoSwitch.EngineControl, Math.Clamp(u.Unit.SwitchAt(LocoSwitch.EngineControl) + direction, (int)EngineControl.Jog, (int)EngineControl.Run));
    }

    /// The driving keys read for a frame (dt seconds) and done; what's held (the horn, bail-off) left set while its key's down. Whether
    /// the horn's key is held (for the cab's horn lever, held or not, to blow it too).
    public static bool Keys(Drive d, double dt)
    {
        foreach (var (id, act) in Pressed)
            if (Bindings.Pressed(id))
                act(d);

        var c = d.Controls;
        if (Bindings.Down("Automatic.Apply"))
            ServiceAt(c, Service(c) is { } at ? at + AutoRate * dt : 0.0);
        if (Bindings.Down("Independent.Apply"))
            Independent(c, c.Independent + IndependentRate * dt);
        if (Bindings.Down("Independent.Release"))
            Independent(c, c.Independent - IndependentRate * dt);
        return Bindings.Down("Horn");
    }

    /// Whether bail-off's key is held.
    public static bool Bailing => Bindings.Down("Independent.Bail");
}
