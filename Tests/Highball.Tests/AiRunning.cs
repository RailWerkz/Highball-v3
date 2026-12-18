using System.Diagnostics;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// A train run by an AI crew (Train.Ai: run as one, every car at one speed, no coupler forces) against the same train run in full,
/// both built in memory (the game not started): the same throttle from a stand on the level and up a 1% grade, and the same brake
/// application from speed; their speeds and stopping distances, and what each costs to run.
public static class AiRunning
{
    public const string Name = "ai-running";

    private const double Ms = 0.44704, Step = 1.0 / 120.0;

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var (name, grade) in new[] { ("Level", 0.0), ("1% up", 0.01) })
        {
            run.Note($"=== {name}: 2 ES44AHs and 40 loaded hoppers, notch 8 from a stand");
            using var full = new Scene(run, grade, ai: false);
            using var ai = new Scene(run, grade, ai: true);
            if (!full.Placed || !ai.Placed)
                continue;
            var (fullTime, aiTime) = (new Stopwatch(), new Stopwatch());
            foreach (var at in new[] { 60.0, 120.0, 240.0, 480.0 })
            {
                fullTime.Start();
                full.RunTo(at, notch: 8, automatic: 0.0);
                fullTime.Stop();
                aiTime.Start();
                ai.RunTo(at, notch: 8, automatic: 0.0);
                aiTime.Stop();
                var (f, a) = (full.Mph, ai.Mph);
                run.Check(Math.Abs(a - f) <= Math.Max(1.0, f * 0.05), $"At {at:0} s: in full {f:0.0} mph, run as one {a:0.0} mph");
            }

            run.Check(ai.Train.Velocity.All(v => v == ai.Train.Velocity[0]) && ai.Train.CouplerForce.All(c => c == 0.0) && ai.Train.Cars.All(c => c.Derailed == Derailment.None),
                "Run as one: every car at one speed, no coupler forces, nothing off the rails");
            run.Check(aiTime.Elapsed.TotalMilliseconds < fullTime.Elapsed.TotalMilliseconds * 0.5,
                $"Costs less: in full {fullTime.Elapsed.TotalMilliseconds / (480.0 / Step) * 1000.0:0.0} µs a step, run as one {aiTime.Elapsed.TotalMilliseconds / (480.0 / Step) * 1000.0:0.0} µs");

            run.Note($"      The train's own step alone: in full {full.StepCost():0.0} µs, run as one {ai.StepCost():0.0} µs");
            using (var bare = new Scene(run, grade, ai: true, hoppers: 0))
                run.Note($"      Run as one, the two engines alone: {bare.StepCost():0.0} µs");
            if (grade > 0.0)
                continue;
            run.Note("=== Brakes: a 15 psi reduction, the throttle off");
            var (fullFrom, aiFrom) = (full.Odometer, ai.Odometer);
            var (fullStopped, aiStopped) = (full.StopUnder(0.47, 600.0), ai.StopUnder(0.47, 600.0));
            var (fd, ad) = (full.Odometer - fullFrom, ai.Odometer - aiFrom);
            run.Check(Math.Abs(ad - fd) <= fd * 0.1, $"Stopped from {full.StartMph:0} mph: in full in {fd:0} m ({fullStopped:0} s), run as one in {ad:0} m ({aiStopped:0} s)");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private sealed class Scene : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "highball-airun-" + Guid.NewGuid().ToString("N"));
        private readonly Simulation _sim;
        private double _t;
        public Train Train { get; } = null!;
        public bool Placed { get; }
        public double StartMph { get; private set; }
        public double Mph => Math.Abs(Train.Velocity[0]) / Ms;
        public double Odometer => Train.Odometer;

        public Scene(Run run, double grade, bool ai, int hoppers = 40)
        {
            Directory.CreateDirectory(_folder);
            var track = new TrackNetwork(_folder, Regions.Load(_folder));
            track.Begin();
            track.LayChain((x, _) => 500.0 + grade * x, [TrackPart.Straight((0.0, 0.0), (30000.0, 0.0))], null, null, "Main");
            track.End();
            _sim = new Simulation(track);
            var id = VehicleLibrary.All.First(v => v.File.Contains("Quad100")).Id;
            var cars = new List<CarSpec> { new("es44ah", 0, false, 0.0, "", ""), new("es44ah", 0, false, 0.0, "", "") };
            cars.AddRange(Enumerable.Range(0, hoppers).Select(_ => new CarSpec(id, 0, false, 1.0, "", "")));
            var why = _sim.Apply(new PlaceCommand(cars, track.Segments.Values.First().Id, true, 2000.0), 0);
            for (var t = 0.0; t < 0.3; t += Step) _sim.Advance(Step);
            Placed = run.Check(_sim.Trains.Count == 1, $"{(ai ? "Run as one" : "In full")}: placed{why}");
            if (!Placed) return;
            Train = _sim.Trains[0];
            if (ai)
                Train.Driver = Train.AiCrew;
            _sim.Apply(new HandbrakesCommand(Train.Id, HandbrakesCommand.AllCars, false), 0);
            // (Its air charged, held where it is.)
            for (var t = 0.0; t < 400.0; t += Step)
            {
                Array.Clear(Train.Velocity);
                Controls(0, 0.0);
                _sim.Advance(Step);
            }
        }

        private void Controls(int notch, double automatic) =>
            (Train.Controls.Reverser, Train.Controls.Notch, Train.Controls.Dynamic, Train.Controls.Automatic, Train.Controls.Independent) = (1, notch, 0.0, automatic, 0.0);

        public void RunTo(double t, int notch, double automatic)
        {
            for (; _t < t - 1e-9; _t += Step)
            {
                Controls(notch, automatic);
                _sim.Advance(Step);
            }
        }

        /// A 15 psi reduction, the throttle off, till it's below so fast (m/s) or so long's gone: how long it took.
        public double StopUnder(double v, double most)
        {
            StartMph = Mph;
            // (The handle where it asks for 15 psi: AirBrake.Reduction.)
            var handle = Enumerable.Range(0, 1001).Select(k => k / 1000.0).First(h => AirBrake.Reduction(h) >= 15.0);
            var gone = 0.0;
            for (; gone < most && Math.Abs(Train.Velocity[0]) > v; gone += Step)
            {
                Controls(0, handle);
                _sim.Advance(Step);
            }

            return gone;
        }

        /// What a step of the train alone costs (µs), and of its air brake alone.
        public double StepCost()
        {
            var watch = Stopwatch.StartNew();
            for (var k = 0; k < 2000; k++)
                Train.Step(Step, _sim.Railway);
            return watch.Elapsed.TotalMilliseconds / 2000.0 * 1000.0;
        }

        public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }
    }
}
