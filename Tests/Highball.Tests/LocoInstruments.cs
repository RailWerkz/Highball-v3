using System.Globalization;
using System.Text;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// A locomotive's instruments through a run (built in memory, the game not started): a DC B40-8 and an AC ES44AH each starting 60
/// loads on the level in notch 8 (and the B40-8 with 5, fast enough to reach its most volts), then in full dynamic brake; their engine, turbo, pressures, main alternator, motors and grids logged.
public static class LocoInstruments
{
    public const string Name = "instruments";

    private const double Ms = 0.44704, Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var log = new StringBuilder();
        foreach (var (loco, n) in new[] { ("b40-8", 60), ("es44ah", 60), ("b40-8", 5) })
        {
            using var s = new Scene(run, loco, n);
            if (!s.Placed) continue;
            var car = s.Train.Cars[0];
            var sys = car.Systems!;
            log.AppendLine($"== {loco}: notch 8 from a stand, {n} loads; then dynamic 8");
            log.AppendLine("     t  phase   mph   rpm  boost manif°F  oil psi water psi fuel psi  water°F  motor A  main V  main A   grid A  grid°F  motor°F  klb  field");
            var (mostVolts, mostGrid, topMph, weakest) = (0.0, 0.0, 0.0, false);
            for (var t = 0.0; t <= 600.0 + 1e-9; t += Step)
            {
                var dynamic = t >= 420.0;
                (s.Notch, s.Dynamic) = dynamic ? (0, 1.0) : t >= 5.0 ? (8, 0.0) : (0, 0.0);
                s.Run();
                mostVolts = Math.Max(mostVolts, car.MainVolts);
                mostGrid = Math.Max(mostGrid, sys.Grid);
                if (!dynamic) topMph = Math.Max(topMph, Math.Abs(s.Train.Speed) / Ms);
                weakest |= !car.Def.Ac && car.Field == car.Def.FieldSteps.Length - 1;
                var every = t < 30.0 || (t >= 420.0 && t < 440.0) ? 1.0 : n < 10 ? 10.0 : 20.0;
                if (Math.Abs(t / every - Math.Round(t / every)) < 1e-6)
                    log.AppendLine(string.Create(CultureInfo.InvariantCulture,
                        $"  {t,4:0}  {(dynamic ? "dyn" : s.Notch > 0 ? "n8" : "idle"),5}  {Math.Abs(s.Train.Speed) / Ms,5:0.0}  {sys.Rpm,4:0}  {sys.BoostPsi,5:0.0}  {F(sys.Manifold),6:0}  {sys.OilPressure,7:0}  {sys.WaterPressure,8:0}  {sys.FuelPressure,7:0}  {F(sys.Water),7:0}  {car.Amps,7:0}  {car.MainVolts,6:0}  {car.MainAmps,6:0}  {car.GridAmps,7:0}  {F(sys.Grid),6:0}  {F(car.MotorTemperature),7:0}  {car.Effort / 4448.2216,4:0}  {(car.Def.Ac ? "-" : car.Def.FieldSteps[car.Field].ToString("0.00", CultureInfo.InvariantCulture)),5}"));
            }

            log.AppendLine($"  most main volts {mostVolts:0}, hottest grids {F(mostGrid):0} °F");
            run.Check(mostVolts <= car.Def.MostVolts + 1.0, $"{loco}: main alternator stays at or under {car.Def.MostVolts:0} V (most {mostVolts:0})");
            run.Check(sys.Grid > Train.Ambient + 50.0, $"{loco}: grids heat in dynamic ({F(sys.Grid):0} °F)");
            if (!car.Def.Ac && n < 10)
                run.Check(topMph < 90.0 && weakest, $"{loco}: shunted to its weakest field, its top speed held by its back EMF ({topMph:0.0} mph)");
        }

        File.WriteAllText(Path.Combine(run.Folder, "instruments.txt"), log.ToString());
        run.Write();
        return 0;
    }

    private static double F(double c) => c * 9.0 / 5.0 + 32.0;

    private sealed class Scene : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "highball-inst-" + Guid.NewGuid().ToString("N"));
        private readonly Simulation _sim;
        public Train Train { get; } = null!;
        public bool Placed { get; }
        public int Notch { get; set; }
        public double Dynamic { get; set; }

        public Scene(Run run, string loco, int n)
        {
            Directory.CreateDirectory(_folder);
            var track = new TrackNetwork(_folder, Regions.Load(_folder));
            track.Begin();
            track.LayChain((_, _) => 500.0, [TrackPart.Straight((0.0, 0.0), (30000.0, 0.0))], null, null, "Main");
            track.End();
            foreach (var seg in track.Segments.Values)
                seg.SpeedLimit = 70.0;
            _sim = new Simulation(track);
            var id = VehicleLibrary.All.First(v => v.File.Contains("Quad100")).Id;
            var cars = new List<CarSpec> { new(loco, 0, false, 0.0, "", "") };
            cars.AddRange(Enumerable.Range(0, n).Select(_ => new CarSpec(id, 0, false, 1.0, "", "")));
            var why = _sim.Apply(new PlaceCommand(cars, track.Segments.Values.First().Id, true, 2000.0, "", Hot: true), 0);
            for (var t = 0.0; t < 0.3; t += Step) _sim.Advance(Step);
            Placed = run.Check(_sim.Trains.Count == 1, $"{loco} and {n} cars placed{why}");
            if (!Placed) return;
            Train = _sim.Trains[0];
            _sim.Apply(new HandbrakesCommand(Train.Id, HandbrakesCommand.AllCars, false), 0);
            for (var t = 0.0; t < 400.0; t += Step)
            {
                Array.Clear(Train.Velocity);
                Run();
            }
        }

        public void Run()
        {
            _sim.Apply(new ControlsCommand(Train.Id, 1, Notch, Dynamic, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
            _sim.Advance(Step);
        }

        public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }
    }
}
