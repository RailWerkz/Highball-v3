using System.Reflection;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The PTC against the dispatcher's orders, on a single main with a siding built in memory (the game not started): slow orders and work
/// zones acknowledged and not, obeyed and not; track and time's end; another train on its track; its link lost; track that isn't PTC's;
/// the clearance number.
public static class PtcOrders
{
    public const string Name = "ptc-orders";

    private const double Ms = 0.44704;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-ptcorders-" + Guid.NewGuid().ToString("N"));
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
            _track.LayChain(_flat, [TrackPart.Straight((0.0, 0.0), (16000.0, 0.0))], null, null, "Main");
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
            foreach (var x in new[] { 1000.0, 4000.0, 8000.0, 12000.0 })
                _track.SignalStretch(MainAt(x), SignalType.ColorLight, _flat);
            _track.End();
            foreach (var s in _track.Segments.Values)
                s.SpeedLimit = 45.0;
            Subdivisions.Save(folder, new Dictionary<string, SubdivisionInfo> { ["Off Sub"] = new("Off Sub", "CSX", "", "", false), ["On Sub"] = new("On Sub") });
            _track.Begin();
            foreach (var s in _track.Segments.Values)
                s.Name = Math.Max(s.From.X, s.To.X) < 2400.0 ? "Off Sub" : "On Sub";
            _track.End();
            var edge = _track.Segments.Values.Where(s => s.Name == "Off Sub").Max(s => Math.Max(s.From.X, s.To.X));
            run.Note($"      PTC track from {edge:0}");
            _sim = new Simulation(_track);
            foreach (var s in _track.Signals.Values.OrderBy(X))
                run.Note($"      #{s.Id} {s.Kind} {(East(s) ? "EB" : "WB")} at {X(s):0}, z {_track.Nodes[s.Joint].Z:0.0}");

            var cpW = _track.Signals.Values.First(s => s.Kind == SignalKind.Controlled && East(s) && X(s) < 2500.0);
            var stop = X(cpW);
            int[] On(double x) => [.. _track.CircuitOf(MainAt(x)).Segments.Where(s => s.TrackType == "Main").Select(s => s.Id)];
            double West(int[] on) => on.Select(id => _track.Segments[id]).Min(s => Math.Min(s.From.X, s.To.X));
            double EastEnd(int[] on) => on.Select(id => _track.Segments[id]).Max(s => Math.Max(s.From.X, s.To.X));
            var zone = On(10000.0);
            var (zoneWest, zoneEast) = (West(zone), EastEnd(zone));
            run.Note($"      Orders over {zoneWest:0} to {zoneEast:0}");
            string? Order(OrderKind kind, int mph, string name, int[] on) => _sim.Apply(new OrderCommand(-1, kind, mph, name, "CP A to CP B", on), 0);
            void NoOrders()
            {
                foreach (var id in _sim.Signals.Orders.Keys.ToList())
                    _sim.Apply(new OrderCommand(id, OrderKind.Slow, 0, "", "", []), 0);
            }

            Scenario("The host's orders");
            Check(Order(OrderKind.Slow, 2, "", zone) is not null && Order(OrderKind.Slow, 25, "", []) is null && _sim.Signals.Orders.Count == 0, "Too slow, or no track: none made");
            Check(Order(OrderKind.Work, 0, " ", zone) is not null, "A work zone with no foreman refused");
            Check(Order(OrderKind.Slow, 25, "", zone) is null && Order(OrderKind.Slow, 30, "", zone) is not null, "One made; another over it refused");
            Check(Order(OrderKind.Work, 0, "SMITH", zone) is null && _sim.Signals.OrdersOn(zone[0]).Count == 2, "A work zone over it too");
            var w = new Highball.Net.MessageWriter();
            Highball.Net.Protocol.WriteOrders(w, _sim.Signals);
            var r = new Highball.Net.MessageReader(w.Bytes.ToArray());
            var copy = new Simulation(_track, remote: true);
            Highball.Net.Protocol.ReadOrders(ref r, copy.Signals);
            Check(copy.Signals.Orders.Count == 2 && copy.Signals.Orders.Values.Zip(_sim.Signals.Orders.Values).All(p => (p.First with { Segments = p.Second.Segments }) == p.Second && p.First.Segments.SequenceEqual(p.Second.Segments))
                && copy.Signals.ClearanceOf(7) == _sim.Signals.ClearanceOf(7), "Told to a joined player's copy, the same, its clearance numbers too");
            var sent = new OrderCommand(3, OrderKind.Work, 0, "SMITH", "X to Y", [1, 2, 3]);
            Highball.Net.Protocol.Write(w, sent);
            r = new Highball.Net.MessageReader(w.Bytes.ToArray());
            Check(Highball.Net.Protocol.ReadCommand(ref r) is OrderCommand got && got.Segments.SequenceEqual(sent.Segments) && (got with { Segments = sent.Segments }) == sent, "The command read back the same");
            var events = new List<SignalEventKind>();
            _sim.Signals.Happened += e => events.Add(e.Kind);
            _sim.Signals.Notice();
            NoOrders();
            _sim.Signals.Notice();
            Check(_sim.Signals.Orders.Count == 0 && events.Count(e => e == SignalEventKind.OrderEnded) == 2, $"Taken off, told of ({string.Join(", ", events)})");
            Check(Enumerable.Range(1, 50).Select(_sim.Signals.ClearanceOf).ToList() is var numbers && numbers.All(n => n is >= 1000 and <= 9999) && numbers.Distinct().Count() > 45, $"Clearance numbers: {string.Join(" ", numbers.Take(5))}");

            Scenario("A slow order, acknowledged");
            Start(zoneWest - 900.0);
            _ptc.TakeAlert();
            Order(OrderKind.Slow, 25, "", zone);
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Directive && _ptc.TakeAlert() && _ptc.Prompt.StartsWith("SPEED RESTRICTION 25 MPH"), $"Alerted: {_ptc.Prompt.Replace('\n', ' ')}");
            Check(_ptc.Last!.Stops.Exists(s => s.Kind == TargetKind.Directive), "A place to stop till it's acknowledged");
            Press("Acknowledge");
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Map && _ptc.Last!.Stops.All(s => s.Kind != TargetKind.Directive) && _ptc.Last.Orders.Count == 1, "Acknowledged: let go");
            Press("Mandatory Directives");
            Check(_ptc.Directives is ["SPEED RESTRICTION\t25 MPH\tCP A TO CP B"], $"Listed: {string.Join(" / ", _ptc.Directives)}".Replace('\t', ' '));
            Press("Main");
            var warned = false;
            Hold(45.0, () => { warned |= _ptc.Warning is not null && _ptc.WarnedMph == 25.0; return warned || _penalty || Front > zoneWest; });
            Check(warned && !_penalty, $"Warned of 25 at {Front:0}, {zoneWest - Front:0} m short");
            var slowed = 45.0;
            while (!_penalty && Front < zoneEast + 5.0 && _train.Cars.Count > 0)
            {
                slowed = Math.Max(slowed - 0.2, 24.0);
                Roll(slowed, 0.1);
            }

            Check(!_penalty && _ptc.Last!.Current == 25.0, $"Slowed, through at 24: no penalty, held to it with its front past the end ({_ptc.Last!.Current})");
            Hold(24.0, () => _penalty || Front > zoneEast + 30.0);
            Roll(24.0, 0.6);
            Check(!_penalty && _ptc.Last!.Current == 45.0 && _ptc.Last.Orders.All(o => o.End < _ptc.Last.Rear), "The whole train past: 45 again");

            Scenario("A slow order not slowed for");
            NoOrders();
            Start(zoneWest - 900.0);
            Order(OrderKind.Slow, 25, "", zone);
            Roll(0.0, 0.6);
            Press("Acknowledge");
            Hold(45.0, () => _penalty || Front > zoneWest);
            Check(_penalty && Front < zoneWest, $"Braked {zoneWest - Front:0} m short");

            Scenario("Not acknowledged");
            NoOrders();
            Start(zoneWest - 900.0);
            Order(OrderKind.Slow, 25, "", zone);
            Hold(45.0, () => _penalty || Front > zoneWest);
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(_penalty && Front < zoneWest && _ptc.Page == PtcPage.Directive, $"Stopped {zoneWest - Front:0} m short, still asking");

            Scenario("One taken off again");
            NoOrders();
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Map && _ptc.Last!.Stops.All(s => s.Kind != TargetKind.Directive), "Let go");

            Scenario("A work zone, not let in");
            Start(zoneWest - 900.0);
            Order(OrderKind.Work, 0, "SMITH", zone);
            Roll(0.0, 0.6);
            Press("Acknowledge");
            Roll(0.0, 0.6);
            Check(_ptc.Last!.Stops.Exists(s => s.Kind == TargetKind.WorkZone), $"A place to stop ({_ptc.Last.Next})");
            Hold(45.0, () => _penalty || Front > zoneWest);
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(_penalty && Front < zoneWest && _ptc.Page == PtcPage.Zone, $"Stopped {zoneWest - Front:0} m short: {_ptc.Prompt.Replace('\n', ' ')}");

            Scenario("Let into it");
            Start(zoneWest - 900.0);
            Roll(0.0, 0.6);
            Press("Acknowledge");
            Hold(30.0, () => _penalty || _ptc.Page == PtcPage.Zone);
            Check(!_penalty, $"Asked {zoneWest - Front:0} m short, no penalty");
            Press("Received");
            Check(_ptc.Last!.Stops.Exists(s => s.Kind == TargetKind.WorkZone), "Received: not yet");
            Press("Confirm");
            Hold(30.0, () => _penalty || Front > zoneWest + 200.0);
            Check(!_penalty && _ptc.Warning is null && _ptc.Page == PtcPage.Map, "Confirmed: in it at 30 mph");
            Roll(0.0, 1.0);
            Check(_ptc.Page == PtcPage.Zone, "Stopped in it: asked again");
            Roll(8.0, 3.0);
            Check(!_penalty, "Moving 3 s: nothing yet");
            Roll(8.0, 4.0);
            Check(_penalty, "7 s: braked");
            Roll(0.0, 1.0);
            _penalty = false;
            Press("Received");
            Press("Confirm");
            Hold(20.0, () => _penalty || Front > zoneEast + 60.0);
            Check(!_penalty, "Confirmed again: out the far end");

            Scenario("Made round a train");
            NoOrders();
            Start(zoneWest + 300.0);
            Roll(20.0, 0.6);
            Check(Order(OrderKind.Work, 0, "SMITH", zone) is not null, "Moving in it: refused");
            Roll(0.0, 0.6);
            Check(Order(OrderKind.Work, 0, "SMITH", zone) is null, "Stood in it: made");
            Roll(0.0, 0.6);
            Press("Acknowledge");
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Zone && !_penalty, "Asked of");
            NoOrders();

            Scenario("Track and time");
            var tnt = On(3500.0);
            var (tntWest, tntEast) = (West(tnt), EastEnd(tnt));
            run.Note($"      Track and time over {tntWest:0} to {tntEast:0}");
            Start(tntWest + 200.0);
            Roll(0.0, 0.6);
            Check(_sim.Apply(new TrackTimeCommand(-1, _train.Id, "T", "A to B", tnt, 3600.0), 0) is null, "Given");
            Roll(0.0, 0.6);
            Check(_ptc.Last!.Next is { Kind: TargetKind.Authority }, $"Its next target the end of it ({_ptc.Last.Next})");
            Hold(30.0, () => _penalty || Front > tntEast);
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(_penalty && Front < tntEast, $"Stopped {tntEast - Front:0} m short of its end");
            _penalty = false;
            Roll(0.0, 1.0);
            _c.Reverser = -1;
            Hold(-15.0, () => _penalty || Front < tntWest - 30.0);
            Check(_penalty && _ptc.Page != PtcPage.Reverse, $"Backing: braked at {Front:0} ({tntWest:0} its other end), never asked");
            _c.Reverser = 1;
            var other = On(7000.0);
            foreach (var t in _sim.Trains.ToList())
                _sim.Remove(t);
            _sim.Apply(new TrackTimeCommand(_sim.Signals.TrackTimes.Keys.First(), 0, "", "", [], 0.0), 0);
            Start(6000.0);
            Check(_ptc.Last!.Stops.All(s => s.Kind != TargetKind.Authority), "Cleared: no end of authority");
            _ = other;

            Scenario("Joint occupancy");
            var lead = Start(7400.0, true);
            Start(6900.0);
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Sharing, $"{_ptc.Prompt}");
            Press("Acknowledge");
            Roll(0.0, 2.0);
            Check(_ptc.Page == PtcPage.Map, "Acknowledged, not asked again");
            _sim.Remove(lead);
            Roll(0.0, 0.6);
            Start(7400.0, true);
            (_train, var mine) = (_sim.Trains[0], _sim.Trains[0]);
            Roll(0.0, 0.6);
            Check(_ptc.Page == PtcPage.Sharing && mine.Id == _ptc.TrainId, "Another: asked of again");

            Scenario("The link lost, acknowledged");
            Start(6000.0);
            _linked = false;
            Roll(20.0, 0.6);
            Check(_ptc.Page == PtcPage.Sync && _ptc.Unlinked && _ptc.State == PtcState.Active, _ptc.Prompt.Replace('\n', ' '));
            Press("Acknowledge");
            Roll(20.0, 60.0);
            Check(_ptc.State == PtcState.Disengaged && !_penalty && _ptc.Page == PtcPage.Map, "Disengaged, no penalty");
            _linked = true;
            Roll(0.0, 0.6);
            Check(_ptc.State == PtcState.Active && !_ptc.Unlinked, "Back: active by itself");

            Scenario("The link lost, not acknowledged");
            Start(6000.0);
            _linked = false;
            Roll(0.0, 31.0);
            Check(_ptc.Page == PtcPage.Degraded && _ptc.State == PtcState.Disengaged && !_penalty, "30 s: degraded");
            _linked = true;
            Roll(0.0, 0.6);
            Check(_ptc.State == PtcState.Active && _ptc.Page == PtcPage.Map, "Back: active by itself");
            _linked = false;
            Roll(0.0, 31.0);
            Roll(5.0, 121.0);
            Check(_penalty, "120 s more: braked");
            _linked = true;

            Scenario("Off PTC track");
            Start(2100.0);
            _c.Reverser = -1;
            Hold(-10.0, () => _penalty || Front < 300.0);
            Check(!_penalty, "Backed off it");
            _c.Reverser = 1;
            Roll(0.0, 1.0);
            _sim.Apply(new SignalCommand(cpW.Id, SignalControl.Stop), 0);
            Check(_ptc.State == PtcState.Disengaged && _ptc.Last!.Off && _ptc.Page == PtcPage.Map, $"Disengaged, no prompt ({_ptc.State}, {_ptc.Page})");
            Roll(55.0, 1.0);
            Check(!_penalty && !_ptc.OverSpeed && _ptc.Warning is null, "55 mph: nothing said");
            Hold(45.0, () => _penalty || Front > edge);
            Free(() => Math.Abs(_train.Velocity[0]) < 0.2);
            Check(_penalty && Front < edge, $"Stopped {edge - Front:0} m short of PTC track");

            Scenario("Back on, its track picked");
            Start(edge - 900.0);
            Hold(15.0, () => _penalty || Front > edge - 500.0);
            Press("Menu 1");
            Press("Select Location");
            if (_ptc.Page == PtcPage.DepartBegin)
                run.Fail("Asked for a departure test");
            Press("Select");
            Press("YES");
            Roll(15.0, 3.0);
            Check(_ptc.State == PtcState.Disengaged && _ptc.Last!.Stops.Count == 0, $"Picked: still disengaged, nothing to stop for ({_ptc.State}, {_ptc.Page})");
            Hold(15.0, () => _penalty || Front > edge + 5.0);
            Roll(15.0, 0.6);
            Check(!_penalty && _ptc.State == PtcState.Active, $"Onto PTC track: {_ptc.State}");
            _c.Reverser = -1;
            Hold(-10.0, () => _penalty || Front < edge - 5.0);
            Roll(-10.0, 0.6);
            Check(!_penalty && _ptc.State == PtcState.Disengaged, $"Off it again: {_ptc.State}");
            _c.Reverser = 1;

            Scenario("The clearance number");
            Start(6000.0);
            foreach (var (name, value) in new (string, object)[] { ("State", PtcState.Initializing), ("Page", PtcPage.Clearance), ("Digits", new int[4]) })
                typeof(Ptc).GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.SetValue(_ptc, value);
            Press("Submit");
            Check(_ptc.Page == PtcPage.Clearance && _ptc.Prompt.Length > 0, _ptc.Prompt);
            var number = _sim.Signals.ClearanceOf(_train.Id);
            for (var k = 0; k < 4; k++)
            {
                while (_ptc.Digits[k] != number / (int)Math.Pow(10, 3 - k) % 10)
                    Press("^");
                Press(">");
            }

            Press("Submit");
            Check(_ptc.Page == PtcPage.TrainId && _ptc.TrainName == DispatchBoard.NameOf(_train).ToUpperInvariant(), $"{number}: {_ptc.TrainName}");

            Scenario("What the dispatcher sees, and lets its crew do");
            Start(9000.0);
            var seen = new List<SignalEvent>();
            _sim.Signals.Happened += seen.Add;
            Interlocking Sync(Simulation to)
            {
                var sent2 = new Highball.Net.MessageWriter();
                Highball.Net.Protocol.WritePtc(sent2, _sim.Signals);
                var got2 = new Highball.Net.MessageReader(sent2.Bytes.ToArray());
                Highball.Net.Protocol.ReadPtc(ref got2, to.Signals);
                return to.Signals;
            }

            void Tell() => _sim.Apply(new PtcCommand(_train.Id, _ptc.Report!), 0);
            Check(_sim.Apply(new PtcPermitCommand(_train.Id, PtcPermit.CutOut), 0) is not null, "Not told of: nothing to let it do");
            Tell();
            Check(_sim.Signals.Ptc[_train.Id] is { State: PtcState.Active, Penalty: false }, $"Told: {_sim.Signals.Ptc[_train.Id]}");
            _sim.Apply(new PtcCommand(_train.Id, new TrainPtc(PtcState.CutOut)), 5);
            Check(_sim.Signals.Ptc[_train.Id].State == PtcState.Active, "Told by someone not driving it: not taken");
            var joinedCopy = new Simulation(_track);
            var heard = new List<SignalEvent>();
            joinedCopy.Signals.Happened += heard.Add;
            Check(Sync(joinedCopy).Ptc[_train.Id] == _sim.Signals.Ptc[_train.Id] && heard.Count == 0, "A joined player's copy the same");
            var told2 = new Highball.Net.MessageWriter();
            Highball.Net.Protocol.Write(told2, new PtcCommand(_train.Id, new TrainPtc(PtcState.Restricted, true, "CC 82.5")));
            var r2 = new Highball.Net.MessageReader(told2.Bytes.ToArray());
            Check(Highball.Net.Protocol.ReadCommand(ref r2) is PtcCommand { Ptc: { State: PtcState.Restricted, Penalty: true, At: "CC 82.5" } }, "Sent and read");
            Roll(60.0, 1.0);
            Tell();
            Check(_ptc.Penalty && seen.Count(e => e.Kind == SignalEventKind.PtcPenalty && e.Id == _train.Id) == 1, $"Over speed: its penalty told of ({_sim.Signals.Ptc[_train.Id]})");
            Roll(60.0, 1.0);
            Tell();
            Sync(joinedCopy);
            Sync(joinedCopy);
            Check(seen.Count(e => e.Kind == SignalEventKind.PtcPenalty) == 1 && heard.Count(e => e.Kind == SignalEventKind.PtcPenalty) == 1, "The once, for both");
            Roll(0.0, 2.0);
            Tell();
            Check(!_sim.Signals.Ptc[_train.Id].Penalty, "Stopped: let go");

            Check(_sim.Apply(new PtcPermitCommand(_train.Id, PtcPermit.Restricted), 0) is null, "Let run at restricted speed");
            _ptc.TakeAlert();
            Roll(0.0, 1.0);
            Check(_ptc.Page == PtcPage.Permit && _ptc.TakeAlert(), $"Prompted: {_ptc.Prompt.Replace('\n', ' ')}");
            Press("Acknowledge");
            Roll(0.0, 1.0);
            Check(_ptc.Page == PtcPage.Map && _ptc.State == PtcState.Active, "Acknowledged, not asked again; still active");
            Press("Restricted Mode On");
            Press("YES");
            Tell();
            Check(_sim.Signals.Ptc[_train.Id].State == PtcState.Restricted && _sim.Signals.Permits.Count == 0, "In restricted mode: told, and that done with");
            Check(_sim.Apply(new PtcPermitCommand(_train.Id, PtcPermit.Restricted), 0) is not null, "Again refused");
            Check(_sim.Apply(new PtcPermitCommand(_train.Id, PtcPermit.CutOut), 0) is null && Sync(joinedCopy).Permits[_train.Id].Permit == PtcPermit.CutOut, "Let cut out");
            Check(heard.Count(e => e.Kind == SignalEventKind.PtcPermitted) == 1 && seen.Count(e => e.Kind == SignalEventKind.PtcPermitted) == 2, "Told of");
            Roll(0.0, 1.0);
            Check(_ptc.Page == PtcPage.Permit, $"Prompted: {_ptc.Prompt}");
            Press("Acknowledge");
            Press("Menu 1");
            Press("Cut Out");
            Press("YES");
            Roll(0.0, 0.5);
            Tell();
            Check(_sim.Signals.Ptc[_train.Id].State == PtcState.CutOut && _sim.Signals.Permits.Count == 0 && _sim.Apply(new PtcPermitCommand(_train.Id, PtcPermit.CutOut), 0) is not null, "Cut out: told");

            Scenario("The subdivisions' file");
            var table = Subdivisions.Load(folder);
            Check(table.Values.Count(s => !s.Ptc) == 1 && table["Off Sub"].Railroad == "CSX" && table["On Sub"].Ptc, "Read back the same");
        }

        private bool _linked = true;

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
            var tests = (Dictionary<string, DepartureTest>)typeof(Ptc).GetField("_tests", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_ptc)!;
            tests[(string)typeof(Ptc).GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_ptc)!] = new DepartureTest(SkyNow, 0.0, 0.0, "", "", true);
            Roll(0.0, 0.6);
            return train;
        }

        private double Front { get { var (leg, along) = _train.Path.At(Train.Margin); return _sim.Railway.Place(leg, along).At.X; } }

        private static DateTime SkyNow => SkyClock.Now is var s ? new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay).AddHours(s.SkyHour) : default;

        private void Step()
        {
            _ptc.Update(0.05, _sim.Railway, _train, _c, _sim.Trains, _sim.Signals, _linked);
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
