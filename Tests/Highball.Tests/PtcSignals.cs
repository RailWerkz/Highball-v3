using System.Reflection;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The PTC against the signals, on a single main with a siding built in memory (the game not started): signals at stop run at and
/// obeyed, clear ones driven through, one that clears as it's come to, one that drops; diverging into the siding; Stop and Proceed;
/// Restricting; switches out on the line; backing out of a block.
public static class PtcSignals
{
    public const string Name = "ptc-signals";

    private const double Ms = 0.44704;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-ptcsignals-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { new Scene(run, folder).Play(); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private sealed class Scene(Run run, string folder)
    {
        private readonly TrackNetwork _track = new(folder, Regions.Load(folder));
        private readonly Func<double, double, double> _flat = (_, _) => 100.0;
        private Simulation _sim = null!;
        private TrackJunction _west = null!, _east = null!;
        private Ptc _ptc = new();
        private TrainControls _c = new();
        private Train _train = null!;
        private bool _penalty, _emergency;

        public void Play()
        {
            _track.Begin();
            _track.LayChain(_flat, [TrackPart.Straight((0.0, 0.0), (9500.0, 0.0))], null, null, "Main");
            _track.End();
            _track.Begin();
            _west = _track.Place(Plan(2500.0, 1.0, Hand.Left)!, _flat);
            _east = _track.Place(Plan(5500.0, -1.0, Hand.Right)!, _flat);
            var (a, b) = (FreeEnd(_west), FreeEnd(_east));
            _track.LayChain(_flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
            _track.End();
            _track.Begin();
            _track.MakeControlPoint(_west, SignalType.ColorLight);
            _track.MakeControlPoint(_east, SignalType.ColorLight);
            foreach (var x in new[] { 1000.0, 4000.0, 8000.0 })
                _track.SignalStretch(MainAt(x), SignalType.ColorLight, _flat);
            _track.End();
            foreach (var s in _track.Segments.Values)
                s.SpeedLimit = 45.0;
            _sim = new Simulation(_track);
            foreach (var s in _track.Signals.Values.OrderBy(X))
                run.Note($"      #{s.Id} {s.Kind} {(East(s) ? "EB" : "WB")} at {X(s):0}, z {_track.Nodes[s.Joint].Z:0.0}");

            var cpW = _track.Signals.Values.First(s => s.Kind == SignalKind.Controlled && East(s) && X(s) < 2500.0);
            var cpE = _track.Signals.Values.First(s => s.Kind == SignalKind.Controlled && East(s) && X(s) is > 4000.0 and < 5500.0 && Math.Abs(_track.Nodes[s.Joint].Z) < 1.0);
            var stop = X(cpW);

            Scenario("Run at a stop signal");
            Start(1000.0);
            Check(_ptc.Last!.Stops.Count > 0 && _ptc.Last.Next is { Kind: TargetKind.Stop }, $"Its next target the signal at stop ({_ptc.Last.Next})");
            var warned = false;
            Hold(45.0, () => { warned |= _ptc.Warning is not null; return _ptc.Penalty || Front > stop; });
            Check(warned && _ptc.Penalty, $"Warned, then braked ({Front:0} of {stop:0})");
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(Front < stop, $"Stopped {stop - Front:0} m short");

            Scenario("Stop obeyed");
            Start(1000.0);
            Hold(45.0, () => _ptc.Warning is not null || Front > stop);
            _c.Automatic = 1.0;
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(!_penalty && Front < stop, $"Braked as warned: no penalty, stopped {stop - Front:0} m short");

            Scenario("Crept up to");
            Start(stop - 250.0);
            var feet = int.MaxValue;
            Hold(6.0, () => { feet = Math.Min(feet, _ptc.Approach ?? feet); return _ptc.Penalty || Front > stop; });
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(feet < 600 && _emergency && Front < stop, $"Counted down to {feet} ft, braked in emergency, stopped {stop - Front:0} m short");

            Scenario("It clears as it's warned of");
            Start(1000.0);
            Hold(45.0, () => _ptc.Warning is not null || Front > stop);
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Proceed), 0);
            Wait45(0.6);
            Check(_ptc.Warning is null && !_ptc.Penalty && _ptc.Last.Stops.All(s => s.Id != cpW.Id), "Let go at once");
            Hold(45.0, () => Front > stop + 400.0);
            Check(!_penalty, "And through it, no penalty");
            Hold(45.0, () => _ptc.Warning is not null || Front > 5400.0);
            Check(_ptc.Warning is not null && !_penalty, $"To the next, at stop: warned at {Front:0}");

            Scenario("Clear all the way through");
            Start(1000.0);
            foreach (var s in new[] { cpW, cpE })
                _sim.Apply(new SignalCommand(s.Id, SignalControl.Fleet), 0);
            var warnings = 0;
            Hold(45.0, () => { warnings += _ptc.Warning is not null && Front < 6500.0 ? 1 : 0; return Front > 6500.0; });
            Check(!_penalty && warnings == 0, $"No warning ({warnings}), no penalty");

            Scenario("It drops in its face");
            Start(1000.0);
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Fleet), 0);
            Hold(45.0, () => Front > stop - 900.0);
            Check(!_penalty && _ptc.Warning is null, "Clear: nothing said");
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Stop), 0);
            Wait45(0.6);
            Check(_ptc.Warning is not null || _ptc.Penalty, $"Dropped: {(_ptc.Penalty ? "braked" : $"warned, {_ptc.Warning} s")} at once");

            Scenario("Into the siding");
            _sim.Apply(new ThrowCommand(_west.Id), 0);
            Wait(1.0);
            Start(1000.0);
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Proceed), 0);
            Roll(0.0, 0.6);
            var shown = _sim.Signals.Shown(cpW);
            Check(_ptc.Last.Stops.All(s => s.Id != cpW.Id) && _ptc.Last.Next is not null, $"{shown.Aspect?.Name}: next target {_ptc.Last.Next}");
            var slow = _ptc.Last.Next?.Mph ?? 0.0;
            Hold(slow - 1.0, () => _penalty || Front > stop + 45.0);
            Check(!_penalty && Front > stop, $"Through at {slow - 1.0} mph, no penalty ({Front:0})");
            Check(_ptc.Last.Current <= slow, $"Held to it on past the signal ({_ptc.Last.Current})");

            Scenario("Stop and Proceed");
            var lead = Start(4200.0, true);
            Start(1000.0);
            foreach (var s in new[] { cpW })
                _sim.Apply(new SignalCommand(s.Id, SignalControl.CallOn), 0);
            Roll(0.0, 0.6);
            Check(_sim.Signals.Shown(cpW).Here == HereIndication.Restricted && _ptc.Last.Slow.Count > 0, $"Called on: {_sim.Signals.Shown(cpW).Aspect?.Name}, restricted past it ({_ptc.Last.Next})");
            Hold(15.0, () => _penalty || Front > stop + 200.0);
            Check(!_penalty && _ptc.Last.Restricted, $"In its block at 15 mph, restricted ({_ptc.Last.Current})");
            Roll(22.0, 0.6);
            Check(_penalty, "At 22, braked");
            _ = lead;

            var auto = _track.Signals.Values.Where(s => s.Kind == SignalKind.Automatic && East(s)).OrderBy(X).ToList();
            var first = auto.FirstOrDefault(s => X(s) > 6000.0);
            if (first is not null)
            {
                Scenario("Stop and Proceed, an automatic");
                var at = X(first);
                Start(at + 400.0, true);
                Start(at - 900.0);
                Roll(0.0, 0.6);
                Check(_sim.Signals.Shown(first).Here == HereIndication.StopProceed, $"#{first.Id} at {_sim.Signals.Shown(first).Aspect?.Name}");
                Check(_ptc.Last.Stops.Exists(s => s.Id == first.Id), "A place to stop, till it has");
                Hold(8.0, () => _penalty || Front > at - 200.0);
                _penalty = false;
                Roll(0.0, 1.0);
                Check(_ptc.Last.Stops.TrueForAll(s => s.Id != first.Id) && _ptc.Last.Next is { Kind: TargetKind.Restricted } or { Mph: 20.0 }, $"Stopped: restricted past it ({_ptc.Last.Next})");
                Hold(12.0, () => _penalty || Front > at + 100.0);
                Check(!_penalty && _ptc.Last.Restricted, "Past it at 12 mph, restricted, no penalty");
            }

            Scenario("Backing out of a block");
            Start(2600.0 + 600.0);
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Stop), 0);
            _c.Reverser = -1;
            Roll(0.0, 0.6);
            Check(_ptc.Last.Fence is not null && _ptc.Last.Reversing, $"A fence behind it ({_ptc.Last.Fence})");
            Hold(-15.0, () => _penalty || Array.IndexOf(_ptc.Keys, "Received") >= 0);
            Check(!_penalty && _ptc.Page == PtcPage.Reverse, "Asked within 2000 feet");
            Press("Received");
            Press("Confirm");
            var fence = _ptc.Last.Fence?.Id;
            Roll(-15.0, 0.6);
            Check(!_penalty && _ptc.Page == PtcPage.Map && (_ptc.Last.Fence is null || _ptc.Last.Fence.Value.Id != fence || fence is null), $"Allowed: fence now {_ptc.Last.Fence}");

            Scenario("Backing out, not allowed");
            Start(2600.0 + 600.0);
            _c.Reverser = -1;
            Hold(-15.0, () => _penalty || Front < 2000.0);
            Check(_penalty, $"Braked at {Front:0}");

            // (A switch by hand out on the line, off a main of its own with no control point near.)
            Scenario("A hand-thrown switch");
            foreach (var t in _sim.Trains.ToList())
                _sim.Remove(t);
            _track.Begin();
            var hand = _track.Place(Plan(7600.0, 1.0, Hand.Right)!, _flat);
            _track.End();
            foreach (var s in _track.Segments.Values)
                s.SpeedLimit = 45.0;
            Start(6600.0);
            Check(_ptc.Last.Stops.All(s => s.Kind != TargetKind.Switch), "Normal: nothing");
            if (!_sim.Signals.AtControlPoint(hand))
            {
                _sim.Apply(new ThrowCommand(hand.Id), 0);
                Roll(0.0, 3.0);
                Check(_sim.Railway.SetOf(hand) == 1 && _ptc.Last.Stops.Exists(s => s.Kind == TargetKind.Switch), $"Reversed: a place to stop ({_ptc.Last.Next})");
                Hold(15.0, () => _ptc.Page == PtcPage.Switch || _penalty);
                Check(_ptc.Prompt.StartsWith("VERIFY") && !_penalty, "Asked of");
                Press("YES");
                Roll(0.0, 0.6);
                Check(_ptc.Last.Stops.TrueForAll(s => s.Kind != TargetKind.Switch) && _ptc.Page == PtcPage.Map, "Said right: let go");
            }
            else
                run.Fail("The switch is a control point's");
        }

        // --- Doing things. ---

        private void Scenario(string name)
        {
            run.Note("");
            run.Note($"=== {name}");
            foreach (var t in _sim.Trains.ToList())
                _sim.Remove(t);
            foreach (var s in _track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled))
                _sim.Signals.Set(s.Id, SignalControl.Stop);
            Wait(TrackNetwork.ControlPointClear + Interlocking.TimeLocking + 1.0);
            foreach (var j in new[] { _west, _east })
                if (_sim.Railway.SetOf(j) != 0)
                    _sim.Apply(new ThrowCommand(j.Id), 0);
            Wait(Interlocking.ThrowHeld + 0.5);
        }

        /// An engine put on the main, its front at a place, facing east, the PTC enforcing on it (or a train just stood there).
        private Train Start(double x, bool stood = false)
        {
            var segment = _track.Segments.Values.Where(s => s.TrackType == "Main").OrderBy(s => s.Part.DistanceTo((x, 0.0))).First();
            var share = segment.Part.ShareOf((x, 0.0));
            var forward = segment.Part.At(1.0).X > segment.Part.At(0.0).X;
            var why = _sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", "")], segment.Id, forward, (forward ? share : 1.0 - share) * segment.Part.Length), 0);
            Wait(0.3);
            if (why is not null)
                run.Fail($"Not placed: {why}");
            var train = _sim.Trains[^1];
            if (stood)
                return train;
            (_train, _ptc, _c, _penalty, _emergency) = (train, new Ptc(), new TrainControls { Reverser = 1, Automatic = 0.0, Independent = 0.0 }, false, false);
            _sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
            Roll(0.0, 60.0);
            var consist = PtcConsist.Of(train);
            consist.Locos[0].Orientation = "FRONT";
            foreach (var (name, value) in new (string, object)[] { ("State", PtcState.Active), ("Consist", consist), ("Located", true), ("Page", PtcPage.Map) })
                typeof(Ptc).GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.SetValue(_ptc, value);
            Roll(0.0, 0.6);
            return train;
        }

        private double Front { get { var (leg, along) = _train.Path.At(Train.Margin); return _sim.Railway.Place(leg, along).At.X; } }

        private void Step()
        {
            _ptc.Update(0.05, _sim.Railway, _train, _c, _sim.Trains, _sim.Signals);
            (_penalty, _emergency) = (_penalty || _ptc.Penalty, _emergency || _c.Emergency);
            var (notch, automatic) = _ptc.Sent(_c.Notch, _c.Automatic);
            _sim.Apply(new ControlsCommand(_train.Id, _c.Reverser, notch, _c.Dynamic, automatic, _c.Emergency, _c.Independent, _c.Sand, _c.Front, _c.Rear, _c.Ditch, _c.Bail, _c.Horn, _c.Bell, _c.LeadSand), 0);
            _sim.Advance(0.05);
        }

        /// Kept at a speed (mph) so long.
        private void Roll(double mph, double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.05) { Array.Fill(_train.Velocity, mph * Ms); Step(); }
        }

        private void Wait45(double seconds) => Roll(45.0, seconds);

        private void Hold(double mph, Func<bool> done)
        {
            for (var t = 0.0; t < 900.0 && !done(); t += 0.05) { Array.Fill(_train.Velocity, mph * Ms); Step(); }
        }

        private void Free(Func<bool> done)
        {
            for (var t = 0.0; t < 300.0 && !done(); t += 0.05) Step();
        }

        private void Wait(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.05) _sim.Advance(0.05);
        }

        private void Press(string label)
        {
            var key = Array.IndexOf(_ptc.Keys, label);
            if (key < 0) run.Fail($"No key {label} on {_ptc.Page}"); else _ptc.Press(key + 1);
        }

        private void Check(bool ok, string what)
        {
            if (ok) run.Pass(what); else run.Fail(what);
        }

        private double X(TrackSignal s) => _track.Nodes[s.Joint].X;
        private bool East(TrackSignal s) => _track.FacingSegment(s) is { } onto && TrackNetwork.Leaving(onto, _track.Nodes[s.Joint]).X > 0.0;
        private JunctionPlan? Plan(double x, double way, Hand hand) => _track.PlanTurnout(MainAt(x), (x, 0.0), (way, 0.0), 10, hand, hand, 4.5);
        private TrackSegment MainAt(double x) => _track.Segments.Values.First(s => s.TrackType == "Main" && !_track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        private TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => _track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
    }
}
