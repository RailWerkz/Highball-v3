using System.Text;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The dynamic brake taken up on a train rolling on the level (built in memory, the game not started): how fast its effort builds on the
/// engine, and the most buff and draft its couplings see, the handle slammed to 8 and notched up a notch every few seconds.
public static class DynamicBuff
{
    public const string Name = "dynamic-buff";

    private const double Ms = 0.44704, Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var log = new StringBuilder();
        foreach (var (name, lading, n, mph, notchEvery) in new[]
                 {
                     ("60 loads, slammed to 8", 1.0, 60, 40.0, 0.0), ("60 loads, a notch every 3 s", 1.0, 60, 40.0, 3.0),
                     ("60 empties, slammed to 8", 0.0, 60, 40.0, 0.0), ("60 empties, a notch every 3 s", 0.0, 60, 40.0, 3.0),
                     ("100 loads, slammed to 8", 1.0, 100, 30.0, 0.0),
                 })
        {
            using var s = new Scene(run, lading, n);
            if (!s.Placed) continue;
            s.Hold(mph * Ms, 4.0);
            log.AppendLine($"== {name} at {mph} mph");
            log.AppendLine("  t s   handle  load  effort kN   most buff kN (at)   most draft kN (at)   mph");
            var (worstBuff, worstDraft) = (0.0, 0.0);
            for (var t = 0.0; t < 40.0; t += Step)
            {
                s.Dynamic = notchEvery <= 0.0 ? 1.0 : Math.Min(Math.Floor(t / notchEvery) + 1.0, 8.0) / 8.0;
                s.Run();
                var forces = s.Train.CouplerForce;
                var buff = forces.Select((f, k) => (f, k)).MinBy(p => p.f);
                var draft = forces.Select((f, k) => (f, k)).MaxBy(p => p.f);
                (worstBuff, worstDraft) = (Math.Min(worstBuff, buff.f), Math.Max(worstDraft, draft.f));
                if (Math.Abs(t / 0.5 - Math.Round(t / 0.5)) < 1e-6)
                    log.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"  {t,4:0.0}  {s.Dynamic,5:0.00}  {s.Train.Cars[0].DynamicLoad,5:0.00}  {s.Train.Cars[0].Effort / 1000.0,8:0}   {-buff.f / 1000.0,8:0} ({buff.k,3})      {draft.f / 1000.0,8:0} ({draft.k,3})    {Math.Abs(s.Train.Velocity[0]) / Ms,5:0.0}"));
            }

            log.AppendLine($"  worst: buff {-worstBuff / 1000.0:0} kN, draft {worstDraft / 1000.0:0} kN");
            run.Check(true, $"{name}: worst buff {-worstBuff / 1000.0:0} kN, draft {worstDraft / 1000.0:0} kN");
        }

        File.WriteAllText(Path.Combine(run.Folder, "dynamic.txt"), log.ToString());
        run.Write();
        return 0;
    }

    private sealed class Scene : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "highball-dyn-" + Guid.NewGuid().ToString("N"));
        private readonly Simulation _sim;
        public Train Train { get; } = null!;
        public bool Placed { get; }
        public double Dynamic { get; set; }

        public Scene(Run run, double lading, int n)
        {
            Directory.CreateDirectory(_folder);
            var track = new TrackNetwork(_folder, Regions.Load(_folder));
            track.Begin();
            track.LayChain((_, _) => 500.0, [TrackPart.Straight((0.0, 0.0), (14000.0, 0.0))], null, null, "Main");
            track.End();
            foreach (var seg in track.Segments.Values)
                seg.SpeedLimit = 60.0;
            _sim = new Simulation(track);
            var id = VehicleLibrary.All.First(v => v.File.Contains("Quad100")).Id;
            var cars = new List<CarSpec> { new("es44ah", 0, false, 0.0, "", "") };
            cars.AddRange(Enumerable.Range(0, n).Select(_ => new CarSpec(id, 0, false, lading, "", "")));
            var why = _sim.Apply(new PlaceCommand(cars, track.Segments.Values.First().Id, true, 4000.0), 0);
            for (var t = 0.0; t < 0.3; t += Step) _sim.Advance(Step);
            Placed = run.Check(_sim.Trains.Count == 1, $"{n} cars placed{why}");
            if (!Placed) return;
            Train = _sim.Trains[0];
            _sim.Apply(new HandbrakesCommand(Train.Id, HandbrakesCommand.AllCars, false), 0);
            for (var t = 0.0; t < (n > 60 ? 900.0 : 400.0); t += Step)
            {
                Array.Clear(Train.Velocity);
                Run();
            }
        }

        public void Run()
        {
            _sim.Apply(new ControlsCommand(Train.Id, 1, 0, Dynamic, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
            _sim.Advance(Step);
        }

        public void Hold(double v, double seconds)
        {
            for (var t = 0.0; t < seconds - 1e-9; t += Step) { Array.Fill(Train.Velocity, v); Run(); }
        }

        public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }
    }
}
