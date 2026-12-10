using System.Reflection;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The PTC's braking against the trains' own, on a straight of track built in memory (the game not started): how far it says a train
/// goes stopping and how far it does, light and heavy, short and long, on the level and downhill; its warnings ignored, and heeded; a stop
/// come up to at speed and at a crawl; NS's tons to each brake.
public static class PtcBrakes
{
    public const string Name = "ptc-brakes";

    private const double Ms = 0.44704, Change = 8000.0;

    public static int Check()
    {
        var run = new Run(Name);
        var stops = new Dictionary<string, double>();
        foreach (var (name, car, lading, n, grade, mph) in new[]
                 {
                     ("engine", "", 0.0, 0, 0.0, 40.0), ("10 loads", "Quad100", 1.0, 10, 0.0, 40.0), ("40 loads", "Quad100", 1.0, 40, 0.0, 40.0),
                     ("100 loads", "Quad100", 1.0, 100, 0.0, 40.0), ("40 empties", "Quad100", 0.0, 40, 0.0, 40.0), ("100 empties", "Quad100", 0.0, 100, 0.0, 40.0),
                     ("40 loads downhill", "Quad100", 1.0, 40, -0.012, 40.0), ("40 loads uphill", "Quad100", 1.0, 40, 0.012, 40.0), ("100 loads slow", "Quad100", 1.0, 100, 0.0, 10.0),
                     ("60 autoracks", "TriLevel89", 1.0, 60, 0.0, 50.0), ("40 wells", "NSC53", 0.0, 40, 0.0, 50.0),
                 })
        {
            using var s = new Scene(run, car, lading, n, grade, 60.0, 60.0);
            if (!s.Placed) continue;
            s.Hold(mph * Ms, 4.0);
            var says = s.Ptc.Stopping ?? double.PositiveInfinity;
            var x0 = s.X;
            s.Controls.Automatic = 1.0;
            s.Free(400.0, () => Math.Abs(s.Train.Velocity[0]) < 0.2);
            var goes = s.X - x0;
            stops[name] = says;
            run.Check(goes <= says, $"{name} at {mph} mph: says {says:0} m, goes {goes:0} m ({says / goes:0.00})");
        }

        run.Check(stops["100 loads"] > stops["100 empties"] && stops["40 loads"] > stops["40 empties"], "Heavy trains' longer than light ones'");
        run.Check(stops["40 loads downhill"] > stops["40 loads"] && stops["40 loads"] > stops["40 loads uphill"], "Downhill longer, uphill shorter");

        // (Into a lower limit, its warning ignored: braked, and down to it in time.)
        foreach (var (n, lading, grade) in new[] { (0, 0.0, 0.0), (40, 1.0, 0.0), (100, 1.0, 0.0), (40, 0.0, 0.0), (40, 1.0, -0.01) })
        {
            using var s = new Scene(run, "Quad100", lading, n, grade, 50.0, 25.0, 5500.0);
            var warned = false;
            var v = 45.0 * Ms;
            for (var t = 0.0; t < 400.0 && !s.Ptc.Penalty && s.X < Change + 500.0; t += 0.05)
            {
                s.Hold(v, 0.05);
                warned |= s.Ptc.Warning is not null;
            }
            run.Check(warned && s.Ptc.Penalty, $"{n} cars {lading} grade {grade}: warning ignored, braked at {s.X:0} m");
            var at = -1.0;
            s.Free(400.0, () => { if (at < 0.0 && s.X >= Change) at = Math.Abs(s.Train.Velocity[0]) / Ms; return Math.Abs(s.Train.Velocity[0]) < 0.2; });
            run.Check(at <= 25.5, at < 0.0 ? $"  stopped short at {s.X:0}" : $"  at the limit at {at:0.0} mph");
            s.Wait(2.0);
            run.Check(!s.Ptc.Penalty, "  let go stopped");
        }

        // (The warning heeded: brakes put on a while after it comes, no penalty.)
        foreach (var (n, lading, set) in new[] { (40, 1.0, 1.0), (100, 1.0, 1.0), (40, 1.0, 0.5), (40, 0.0, 0.5) })
        {
            using var s = new Scene(run, "Quad100", lading, n, 0.0, 50.0, 25.0, 5500.0);
            while (s.Ptc.Warning is null && s.X < Change) s.Hold(45.0 * Ms, 0.05);
            s.Hold(45.0 * Ms, 5.0);
            s.Controls.Automatic = set;
            var penalty = false;
            s.Free(200.0, () => { penalty |= s.Ptc.Penalty; return Math.Abs(s.Train.Velocity[0]) < 25.0 * Ms; });
            run.Check(!penalty && s.X < Change, $"{n} cars {lading}: braked ({set}) 5 s after its warning, no penalty; down to 25 at {Change - s.X:0} m short");
        }

        // (A stop ahead: at speed, short of it; at a crawl, closer, in emergency; told too little weight, past it.)
        foreach (var (mph, n, tons) in new[] { (45.0, 40, -1), (45.0, 100, -1), (6.0, 40, -1), (45.0, 100, 1500) })
        {
            using var s = new Scene(run, "Quad100", 1.0, n, 0.0, 50.0, 0.0, mph < 10.0 ? 7600.0 : 5000.0);
            if (tons > 0) (s.Ptc.Consist!.Tons, s.Ptc.Consist.Brakes) = (tons, 100);
            var feet = int.MaxValue;
            while (!s.Ptc.Penalty && s.X < Change) { s.Hold(mph * Ms, 0.05); feet = Math.Min(feet, s.Ptc.Approach ?? int.MaxValue); }
            var emergency = false;
            s.Free(300.0, () => { emergency |= s.Controls.Emergency; return Math.Abs(s.Train.Velocity[0]) < 0.2; });
            run.Check(mph < 10.0 ? emergency : true, $"Stop at {mph} mph, {n} loads{(tons > 0 ? $" said to be {tons} t" : "")}: {(emergency ? "emergency" : "full service")}, banner down to {(feet == int.MaxValue ? "none" : feet)} ft");
            run.Check(tons > 0 || s.X < Change, $"  stopped {Change - s.X:0} m short");
        }

        // (NS track: 50 mph heavy, 60 light; CSX, the track's.)
        foreach (var (rules, lading, most) in new[] { ("NS-Standard", 1.0, 50.0), ("NS-Standard", 0.0, 60.0), ("CSX-Standard", 1.0, 70.0) })
        {
            using var s = new Scene(run, "Quad100", lading, 40, 0.0, 70.0, 70.0, 1000.0, rules);
            run.Check(s.Ptc.Last?.Current == most, $"{rules}, {(lading > 0.0 ? "loads" : "empties")}: most {s.Ptc.Last?.Current} mph");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// A train on a long straight, its limit one thing to Change and another past it, its brakes charged and the PTC enforcing.
    private sealed class Scene : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "highball-ptc-" + Guid.NewGuid().ToString("N"));
        private readonly Simulation _sim;
        public Train Train { get; } = null!;
        public Ptc Ptc { get; } = new();
        public TrainControls Controls { get; } = new();
        public bool Placed { get; }

        public Scene(Run run, string car, double lading, int n, double grade, double limit, double after, double from = 4000.0, string rules = "CSX-Standard")
        {
            Directory.CreateDirectory(_folder);
            var track = new TrackNetwork(_folder, Regions.Load(_folder));
            track.Begin();
            track.LayChain((x, _) => 500.0 + x * grade, [TrackPart.Straight((0.0, 0.0), (Change, 0.0)), TrackPart.Straight((Change, 0.0), (14000.0, 0.0))], null, null, "Main");
            track.End();
            foreach (var s in track.Segments.Values)
                (s.SpeedLimit, s.RuleSet) = (s.Part.At(0.5).X < Change ? limit : after, rules);
            _sim = new Simulation(track);
            var id = car.Length == 0 ? "" : VehicleLibrary.All.First(v => v.File.Contains(car)).Id;
            var first = track.Segments.Values.First(s => s.Part.At(0.5).X < Change);
            // (Along it: the train's front.)
            var cars = new List<CarSpec> { new("es44ah", 0, false, 0.0, "", "") };
            cars.AddRange(Enumerable.Range(0, n).Select(_ => new CarSpec(id, 0, false, lading, "", "")));
            var why = _sim.Apply(new PlaceCommand(cars, first.Id, true, from), 0);
            for (var t = 0.0; t < 0.3; t += 0.05) _sim.Advance(0.05);
            Placed = run.Check(_sim.Trains.Count == 1, $"{n} {car} placed{why}");
            if (!Placed) return;
            Train = _sim.Trains[0];
            _sim.Apply(new HandbrakesCommand(Train.Id, HandbrakesCommand.AllCars, false), 0);
            Controls.Reverser = 1;
            (Controls.Automatic, Controls.Independent) = (0.0, 0.0);
            Wait(0.1);
            // (The brakes charged, as a train that's been standing is.)
            for (var t = 0.0; t < (n > 60 ? 900.0 : 400.0); t += 0.05)
            {
                Array.Clear(Train.Velocity);
                _sim.Advance(0.05);
            }
            void Put(string name, object value) => typeof(Ptc).GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.SetValue(Ptc, value);
            var consist = PtcConsist.Of(Train);
            consist.Locos[0].Orientation = "FRONT";
            Put("State", PtcState.Active); Put("Consist", consist); Put("Located", true);
            Wait(0.5);
        }

        public double X { get { var (leg, along) = Train.Path.At(Train.Margin); return _sim.Railway.Place(leg, along).At.X; } }

        private void Step()
        {
            Ptc.Update(0.05, _sim.Railway, Train, Controls, _sim.Trains);
            var (notch, automatic) = Ptc.Sent(Controls.Notch, Controls.Automatic);
            _sim.Apply(new ControlsCommand(Train.Id, Controls.Reverser, notch, 0.0, automatic, Controls.Emergency, Controls.Independent, false, default, default, false, false, false, false, false), 0);
            _sim.Advance(0.05);
        }

        public void Wait(double seconds) { for (var t = 0.0; t < seconds; t += 0.05) Step(); }

        public void Hold(double v, double seconds)
        {
            for (var t = 0.0; t < seconds - 1e-9; t += 0.05) { Array.Fill(Train.Velocity, v); Step(); }
        }

        public void Free(double seconds, Func<bool> done)
        {
            for (var t = 0.0; t < seconds && !done(); t += 0.05) Step();
        }

        public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }
    }
}
