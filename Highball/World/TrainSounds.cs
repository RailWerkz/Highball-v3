using System.Numerics;
using Highball.Sim;
using RailWerkz.Core.Audio;

namespace Highball.World;

/// The locomotives' sounds, heard from the camera: each engine within reach given its emitters (its engine, its start, its compressor,
/// its radiator fans, its dynamic brake's blowers, its traction motors at each truck), each made as the camera comes within its reach
/// and let go as it leaves it, placed where its vehicle has it (VehicleSounds.At) and following its systems as the simulation has them
/// (a joined player's copy too). Its engine's sound set's bank (Vehicle.xml's Sounds Engine) and the Locos bank are loaded as they're
/// first wanted.
public sealed class TrainSounds : IDisposable
{
    /// How far each is heard (metres; let go a little further out than it's made, so it doesn't flicker at the edge).
    private const double EngineReach = 1500.0, CompressorReach = 300.0, FanReach = 400.0, DynamicReach = 800.0, MotorReach = 200.0, LetGo = 1.1;

    /// The Locos bank: what every engine shares (its dynamic brake's blowers, its traction motors).
    private const string LocosBank = "Locos";

    private readonly Dictionary<long, Loco> _locos = [];
    private readonly List<Emitter> _once = [];
    private readonly HashSet<long> _seen = [];

    /// Each engine's emitters brought up to date for this frame's poses, heard from the camera (world metres), over dt seconds.
    public void Update(IReadOnlyList<VehiclePose> poses, Simulation simulation, TerrainSource source, (double X, double Y, double Z) camera, float dt)
    {
        _seen.Clear();
        foreach (var pose in poses)
        {
            var (trainId, index) = ((int)(pose.Key / TrainPoses.KeysPerTrain), (int)(pose.Key % TrainPoses.KeysPerTrain));
            if (simulation.Trains.FirstOrDefault(t => t.Id == trainId) is not { } train || index >= train.Cars.Count)
                continue;
            var car = train.Cars[index];
            if (car.Systems is not { } systems || car.Def.Sounds.Engine is not { Length: > 0 } set)
                continue;
            var (wx, wz) = source.FromRoute((pose.Body.At.X, pose.Body.At.Z));
            var (dx, dy, dz) = (wx - camera.X, pose.Body.At.Y - camera.Y, wz - camera.Z);
            var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (distance > EngineReach * LetGo && !_locos.ContainsKey(pose.Key))
                continue;
            _seen.Add(pose.Key);
            if (!_locos.TryGetValue(pose.Key, out var loco))
                _locos[pose.Key] = loco = new Loco(set);
            loco.Update(this, car, systems, train.Velocity[index], pose, source, camera, distance, dt);
        }

        foreach (var key in _locos.Keys.Where(k => !_seen.Contains(k)).ToList())
        {
            _locos[key].Dispose();
            _locos.Remove(key);
        }

        for (var k = _once.Count - 1; k >= 0; k--)
            if (!_once[k].Playing)
            {
                _once[k].Dispose();
                _once.RemoveAt(k);
            }
    }

    /// An event played once where it's placed, let go once it's done.
    private void Once(string path, float3 at, float3 velocity)
    {
        if (Emitter.Make(path) is not { } emitter)
            return;
        emitter.Place(at, velocity, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        emitter.Start();
        _once.Add(emitter);
    }

    public void Dispose()
    {
        foreach (var loco in _locos.Values)
            loco.Dispose();
        _locos.Clear();
        foreach (var emitter in _once)
            emitter.Dispose();
        _once.Clear();
    }

    /// One engine's emitters: each there while the camera's within its reach (and what it follows is sounding).
    private sealed class Loco(string set) : IDisposable
    {
        private Emitter? _start, _engine, _compressor, _fan, _dynamic, _dynamic2, _frontMotor, _rearMotor;
        private EngineState _was = EngineState.Stopped;
        private bool _compressing;
        private bool _banks;

        private string Path(string name) => $"event:/Engines/{set}/{name}";

        public void Update(TrainSounds sounds, TrainCar car, LocoSystems systems, double speed, VehiclePose pose, TerrainSource source,
            (double X, double Y, double Z) camera, double distance, float dt)
        {
            if (!_banks)
            {
                AudioEngine.LoadBank(set);
                AudioEngine.LoadBank(LocosBank);
                _banks = true;
            }

            // (Where its body is, how fast it's going (for Doppler: the simulation's speed along it, steady, not its drawn place from frame
            // to frame), and where each of its sounds is from the camera.)
            var (wx, wz) = source.FromRoute((pose.Body.At.X, pose.Body.At.Z));
            var turn = pose.Body.Turn;
            var forward = Vector3.Transform(Vector3.UnitZ, turn);
            var up = Vector3.Transform(Vector3.UnitY, turn);
            var (f, u) = (new float3(forward.X, forward.Y, forward.Z), new float3(up.X, up.Y, up.Z));
            var along = (float)(speed * car.Facing);
            var velocity = new float3(f.X * along, f.Y * along, f.Z * along);
            float3 At(string name)
            {
                var (x, y, z) = car.Def.Sounds.At(name, car.Def.Length);
                var r = Vector3.Transform(new Vector3((float)x, (float)y, (float)z), turn);
                return new float3((float)(wx + r.X - camera.X), (float)(pose.Body.At.Y + r.Y - camera.Y), (float)(wz + r.Z - camera.Z));
            }

            float3 Truck(PartPose truck)
            {
                var (tx, tz) = source.FromRoute((truck.At.X, truck.At.Z));
                return new float3((float)(tx - camera.X), (float)(truck.At.Y + 0.6 - camera.Y), (float)(tz - camera.Z));
            }

            // (Its start (the recording of it cranking, catching and settling): from as it begins cranking. Over the last StartFade of
            // its Crank (timed to the recording) its engine's own sound comes in at idle under it, crossfaded with even power, as Run8's
            // idle does, the start gone as it runs. Its engine: from then till it's stopped, its speed and load followed.)
            var state = systems.State;
            if (state == EngineState.Cranking && _was != EngineState.Cranking && distance <= EngineReach)
                _start ??= Emitter.Make(Path("Start"));
            _was = state;
            var fade = car.Def.Sounds.StartFade;
            var handing = state == EngineState.Cranking && systems.StateLeft <= fade;
            var handed = state == EngineState.Cranking ? (handing ? (float)Math.Clamp(1.0 - systems.StateLeft / fade, 0.0, 1.0) : 0f) : 1f;
            if (_start is not null)
            {
                if (state != EngineState.Cranking || distance > EngineReach * LetGo)
                {
                    _start.Dispose();
                    _start = null;
                }
                else
                {
                    _start.Place(At("Exhaust"), velocity, f, u);
                    _start.Volume = MathF.Cos(handed * MathF.PI * 0.5f);
                    _start.Start();
                }
            }

            var running = state is EngineState.Running or EngineState.Stopping;
            if (Keep(ref _engine, running || handing, distance, EngineReach, Path("Engine")) is { } engine)
            {
                engine.Place(At("Exhaust"), velocity, f, u);
                engine.Set("RPM", (float)(handing ? car.Def.Engine.NotchRpm[0] : systems.Rpm));
                engine.Set("Load", (float)Math.Clamp(Math.Abs(car.Load), 0.0, 1.0));
                engine.Volume = MathF.Sin(handed * MathF.PI * 0.5f);
                engine.Start();
            }

            // (Its compressor while it pumps, unloading with a blast as it stops.)
            if (_compressing && !car.Compressing && distance <= CompressorReach)
                sounds.Once(Path("CompressorStop"), At("Compressor"), velocity);
            _compressing = car.Compressing;
            if (Keep(ref _compressor, car.Compressing, distance, CompressorReach, Path("Compressor")) is { } compressor)
            {
                compressor.Place(At("Compressor"), velocity, f, u);
                compressor.Start();
            }


            // (Its radiator fans while any turn (if its set has them: Run8's GE's have none), with its engine's speed; its dynamic
            // brake's blowers as it brakes.)
            if (Keep(ref _fan, running && systems.FansOn > 0, distance, FanReach, Path("Fan")) is { } fan)
            {
                fan.Place(At("Fan1"), velocity, f, u);
                fan.Set("RPM", (float)systems.Rpm);
                fan.Start();
            }

            var braking = car.DynamicLoad > 0.01;
            if (Keep(ref _dynamic, braking, distance, DynamicReach, Path("Dynamic")) is { } dynamic)
            {
                dynamic.Place(At("Dynamic"), velocity, f, u);
                dynamic.Set("Load", (float)car.DynamicLoad);
                dynamic.Start();
            }

            if (Keep(ref _dynamic2, braking && car.Def.Sounds.Blowers > 1, distance, DynamicReach, Path("Dynamic")) is { } dynamic2)
            {
                dynamic2.Place(At("Dynamic2"), velocity, f, u);
                dynamic2.Set("Load", (float)car.DynamicLoad);
                dynamic2.Start();
            }

            // (Its traction motors at each truck, with its speed and how hard they're working, powering or braking.)
            var kmh = (float)(Math.Abs(speed) * 3.6);
            var work = (float)Math.Clamp(Math.Max(Math.Abs(car.Load), car.DynamicLoad), 0.0, 1.0);
            var turning = kmh > 0.5f;
            foreach (var (motor, truck) in new[] { (Keep(ref _frontMotor, turning, distance, MotorReach, "event:/Locos/TractionMotor"), pose.FrontTruck),
                         (Keep(ref _rearMotor, turning, distance, MotorReach, "event:/Locos/TractionMotor"), pose.RearTruck) })
                if (motor is not null)
                {
                    motor.Place(Truck(truck), velocity, f, u);
                    motor.Set("Speed", kmh);
                    motor.Set("Load", work);
                    motor.Start();
                }
        }

        /// An emitter kept while it's wanted and the camera's within its reach (made as both come true, started once it's placed, let go
        /// as either stops being); the emitter, while it's kept.
        private static Emitter? Keep(ref Emitter? emitter, bool wanted, double distance, double reach, string path)
        {
            var keep = wanted && distance <= reach * (emitter is null ? 1.0 : LetGo);
            if (!keep)
            {
                emitter?.Dispose();
                emitter = null;
                return null;
            }

            emitter ??= Emitter.Make(path);

            return emitter;
        }

        public void Dispose()
        {
            foreach (var emitter in new[] { _start, _engine, _compressor, _fan, _dynamic, _dynamic2, _frontMotor, _rearMotor })
                emitter?.Dispose();
            (_start, _engine, _compressor, _fan, _dynamic, _dynamic2, _frontMotor, _rearMotor) = (null, null, null, null, null, null, null, null);
        }
    }
}
