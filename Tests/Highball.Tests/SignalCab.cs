using Brutal.ImGuiApi;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The ES44AH put on the track a way back from the nearest signal to where the route opens, its cab facing it, then pictures from its
/// cab: straight ahead out of the window, then looking round at its PTC screen, and closer; then driven off towards the signal, its
/// PTC screen pictured as it speeds up.
public sealed class SignalCab : ITest
{
    public string Name => "signal-cab";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// How far back from the signal the engine's put (metres along the track).
    private const double Back = 400.0;

    /// The signal it's put behind (its joint's node).
    private int _joint = -1;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: "es44ah", place: Pick))
            yield return step;
        if (!scene.Ready)
            yield break;

        // (Facing the signal: turned round if its cab's looking away from it.)
        var railway = scene.Simulation.Railway;
        var train = scene.Train;
        bool Ahead() => Ptc.Read(railway, train, 0).Ahead.Any(s => s.Leg.End.Id == _joint || s.Leg.Start.Id == _joint);
        if (!Ahead())
        {
            train.Cars[0].Reversed = !train.Cars[0].Reversed;
            run.Note("NOTE  Engine turned to face the signal");
        }

        run.Check(Ahead(), "Signal ahead of the cab");
        var look = Ptc.Read(railway, train, 0);
        run.Note($"NOTE  Ahead: {look.Ahead.Count} legs, {(look.Ahead.Count > 0 ? look.Ahead[^1].End : 0):0} m; behind {(look.Behind.Count > 0 ? look.Behind[^1].End : 0):0} m; limits {look.Limits.Count}; track {look.Track}");

        Input.Press(ImGuiKey._1);
        yield return Step.For(5.0);
        if (!run.Check(scene.Shown == "Cab", $"Cab view shown ({scene.Shown})"))
            yield break;
        run.Shot("4-cab");

        var cab = Peek.Field<App.CabCamera>(scene.Screen, "_cab");
        foreach (var (turn, tilt, zoom, name) in new[] { (-0.62f, -0.34f, 1f, "5-ptc"), (-0.94f, -0.17f, 1.8f, "6-ptc-close") })
        {
            Peek.Set(cab, "_turnTarget", turn);
            Peek.Set(cab, "_tiltTarget", tilt);
            Peek.Set(cab, "_zoomTarget", zoom);
            yield return Step.For(2.0);
            run.Shot(name);
        }

        // (The PTC's map: told its track but not enforcing, then enforcing.)
        void Put(string name, object value) => typeof(Ptc).GetProperty(name)!.SetValue(Peek.Field<Ptc>(scene.Screen, "_ptc"), value);
        Put("Consist", PtcConsist.Of(train));
        Put("Located", true);
        var screen = Peek.Field<Ptc>(scene.Screen, "_ptc");
        foreach (var (state, page, name) in new[] { (PtcState.Restricted, PtcPage.Map, "6a-ptc-restricted"), (PtcState.Active, PtcPage.RestrictOn, "6b-ptc-restrict-ask"),
                     (PtcState.Active, PtcPage.Menu, "6c-ptc-menu"), (PtcState.Disengaged, PtcPage.Degraded, "6d-ptc-degraded"), (PtcState.Active, PtcPage.Map, "6e-ptc-active") })
        {
            Put("State", state);
            Put("Page", page);
            Put("Parked", name.StartsWith("6c"));
            Peek.Set(screen, "_degrading", page == PtcPage.Degraded ? 90.0 : null!);
            yield return Step.For(1.0);
            run.Shot(name);
        }

        // Moving: the handbrakes off, the brakes released, the reverser ahead and the throttle open (as the player's controls are set by
        // the cab's levers), pictures of the PTC screen as it speeds up (stopping at a
        // warning, if PTC gives one first).
        Peek.Set(cab, "_zoomTarget", 1f);
        Peek.Set(cab, "_turnTarget", -0.62f);
        Peek.Set(cab, "_tiltTarget", -0.34f);
        var link = Peek.Field<Net.GameLink>(scene.Screen, "_link");
        run.Check(link.Send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false)) is null, "Handbrakes released");
        var controls = Peek.Field<TrainControls>(scene.Screen, "_controls");
        (controls.Automatic, controls.Independent, controls.Reverser) = (0.0, 0.0, 1);
        controls.SetNotch(TrainControls.Notches);
        var ptc = Peek.Field<Ptc>(scene.Screen, "_ptc");
        double Mph() => Math.Abs(train.Velocity[0]) * RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;
        foreach (var (mph, name) in new[] { (12.0, "7-moving-12mph"), (22.0, "8-moving-22mph") })
        {
            yield return Step.Until(() => Mph() >= mph || ptc.Warning is not null || ptc.Penalty, 120, $"{mph} mph");
            run.Note($"NOTE  {name}: {Mph():0.0} mph, SD {ptc.Stopping ?? 0.0:0} m, warning {ptc.Warning?.ToString() ?? "none"}, penalty {ptc.Penalty}");
            yield return Step.For(0.5);
            run.Shot(name);
            if (ptc.Warning is not null || ptc.Penalty)
                break;
        }

        controls.SetNotch(0);
    }

    /// A place on the track Back behind the nearest (non-dwarf) signal to where the route opened, on the track leading to it.
    private (double X, double Y, double Z)? Pick(Railway railway, (double X, double Z) opened)
    {
        var network = railway.Network;
        foreach (var signal in network.Signals.Values.Where(s => !s.Dwarf)
                     .Select(s => (Signal: s, Node: network.Nodes.TryGetValue(s.Joint, out var n) ? n : null))
                     .Where(p => p.Node is not null)
                     .OrderBy(p => (p.Node!.X - opened.X) * (p.Node.X - opened.X) + (p.Node.Z - opened.Z) * (p.Node.Z - opened.Z)))
        {
            var node = signal.Node!;
            if (network.FacingSegment(signal.Signal) is not { } onto)
                continue;
            foreach (var from in node.Segments.Where(s => s != onto))
            {
                var steps = Ptc.Walk(railway, new Leg(from, from.From == node), 0.0, Back);
                if (steps.Count == 0 || steps[^1].End < Back - 1.0)
                    continue;
                _joint = node.Id;
                var last = steps[^1];
                return railway.Place(last.Leg, last.To).At;
            }
        }

        return null;
    }
}
