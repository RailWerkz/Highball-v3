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
    /// How much of being inside the cab an engine's own sound (its running and its start) is heard with: less muffled and quieter in there
    /// than everything else (Emitter.CabShare), so it's heard well over the rest from its cab.
    private const float EngineInCab = 0.7f;

    private const double EngineReach = 1500.0, CompressorReach = 300.0, FanReach = 400.0, HepReach = 300.0, DynamicReach = 800.0, MotorReach = 200.0, LetGo = 1.1;

    /// How far a horn and a bell are heard (metres: Run8's horn's still heard at 2 km; its bell's gone by 300 m).
    private const double HornReach = 3000.0, BellReach = 300.0;

    /// The Locos bank: what every engine shares (its dynamic brake's blowers, its traction motors).
    private const string LocosBank = "Locos";

    /// Every horn's and every bell's (an event each, named by its recording).
    private const string HornsBank = "Horns", BellsBank = "Bells";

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
            var lead = index == train.LeadUnit;
            var reach = lead && train.Controls.Horn ? HornReach : EngineReach;
            if (distance > reach * LetGo && !_locos.ContainsKey(pose.Key))
                continue;
            _seen.Add(pose.Key);
            if (!_locos.TryGetValue(pose.Key, out var loco))
                _locos[pose.Key] = loco = new Loco(set, pose.Key);
            loco.Update(this, car, systems, train.Velocity[index], pose, source, camera, distance, dt, lead && train.Controls.Horn, lead && train.Controls.Bell);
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
    private void Once(string path, float3 at, float3 velocity, float volume, float dull)
    {
        if (Emitter.Make(path) is not { } emitter)
            return;
        emitter.Place(at, velocity, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        emitter.Volume = volume;
        emitter.Set("Dull", dull);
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
    private sealed class Loco(string set, long key) : IDisposable
    {
        private Emitter? _start, _shutdown, _engine, _compressor, _fan, _hep, _dynamic, _dynamic2, _frontMotor, _rearMotor, _horn, _bell;

        /// Its horns, bells and compressors let go, sounding out their tails (still placed on it), each let go once it's done.
        private readonly List<(Emitter Emitter, string At)> _tails = [];

        /// The horn and bell it sounds now (one changed: the old let go, the new made as it's next wanted).
        private string _hornName = "", _bellName = "";
        private EngineState _was = EngineState.Stopped;

        /// How far its shutdown's recording has taken over from its engine's own sound (0 to 1, over ShutdownFade seconds).
        private float _shutting;

        private const float ShutdownFade = 0.6f;

        private bool _compressing;
        private bool _banks;

        /// Its own, from its place in its train (0 to 1): how much higher or lower its sounds play than others of its kind (SoundTuning
        /// PitchSpread either way, so a consist's engines aren't in step), and, as Run8 gives each unit one, how hard its blowers turn
        /// whatever its grids take while it's in dynamic (a GE's: SoundTuning Floor and FloorSpread).
        private readonly float _pitchShare = Hashed(key, 1), _floorShare = Hashed(key, 2);

        /// Its blowers' speed (as a share of their most), spun up and down at their own pace (SoundTuning BlowerUp, BlowerDown), as
        /// Run8's follow its braking force, eased up and down.
        private double _blower;

        /// Its engine's load as its sound has it: following the load at Run8's pace (its diesel events' Load seeks 0.12 a second), so it
        /// loads up and eases off over several seconds as Run8's does.
        private float _load;

        /// How fast its engine's sound follows the load (a share of the most a second), as Run8's.
        private const float LoadSeek = 0.12f;

        private static float Hashed(long key, int salt)
        {
            var h = (ulong)key * 0x9E3779B97F4A7C15UL + (ulong)salt * 0xBF58476D1CE4E5B9UL;
            h ^= h >> 31;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 29;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }

        private string Path(string name) => $"event:/Engines/{set}/{name}";

        public void Update(TrainSounds sounds, TrainCar car, LocoSystems systems, double speed, VehiclePose pose, TerrainSource source,
            (double X, double Y, double Z) camera, double distance, float dt, bool horning, bool ringing)
        {
            if (!_banks)
            {
                AudioEngine.LoadBank(set);
                AudioEngine.LoadBank(LocosBank);
                AudioEngine.LoadBank(HornsBank);
                AudioEngine.LoadBank(BellsBank);
                _banks = true;
            }

            // (As it's tuned: its set's levels, its own pitch, and how dull its distance makes it.)
            var tune = SoundTuning.Current;
            var levels = tune.For(set);
            var pitch = 1f + (_pitchShare - 0.5f) * 2f * tune.PitchSpread;
            var dull = tune.Dull(distance);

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
            if (state == EngineState.Cranking && _was != EngineState.Cranking && distance <= EngineReach && _start is null && Emitter.Make(Path("Start")) is { } start)
            {
                start.CabShare = EngineInCab;
                _start = start;
            }

            // (Its shutdown, if its set has a recording of it: from as it's stopped, its engine's own sound faded out under it, then left
            // to run out. A set without one has its engine's sound run down with its speed.)
            if (state == EngineState.Stopping && _was == EngineState.Running && distance <= EngineReach && _shutdown is null && Emitter.Make(Path("Shutdown")) is { } shutdown)
            {
                shutdown.CabShare = EngineInCab;
                _shutdown = shutdown;
                _shutting = 0f;
            }

            if (_shutdown is not null)
            {
                _shutting = Math.Min(_shutting + dt / ShutdownFade, 1f);
                _shutdown.Place(At("Exhaust"), velocity, f, u);
                _shutdown.Pitch = pitch;
                _shutdown.Set("Dull", dull);
                _shutdown.Volume = MathF.Sin(_shutting * MathF.PI * 0.5f) * SoundTuning.Gain(levels.Engine);
                _shutdown.Start();
                if (state != EngineState.Stopping && !_shutdown.Playing || distance > EngineReach * LetGo)
                {
                    _shutdown.Dispose();
                    _shutdown = null;
                }
            }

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
                    _start.Pitch = pitch;
                    _start.Set("Dull", dull);
                    _start.Volume = MathF.Cos(handed * MathF.PI * 0.5f) * SoundTuning.Gain(levels.Start);
                    _start.Start();
                }
            }

            var running = state is EngineState.Running or EngineState.Stopping;
            var shut = state == EngineState.Stopping && _shutdown is not null ? _shutting : 0f;
            if (Keep(ref _engine, (running || handing) && shut < 1f, distance, EngineReach, Path("Engine")) is { } engine)
            {
                engine.CabShare = EngineInCab;
                engine.Place(At("Exhaust"), velocity, f, u);
                var rpm = handing ? car.Def.Engine.NotchRpm[0] : systems.Rpm;
                var load = (float)Math.Clamp(Math.Abs(car.Load), 0.0, 1.0);
                _load += Math.Clamp(load - _load, -LoadSeek * dt, LoadSeek * dt);
                engine.Set("RPM", (float)rpm);
                engine.Set("Load", _load);
                engine.Volume = MathF.Sin(handed * MathF.PI * 0.5f) * MathF.Cos(shut * MathF.PI * 0.5f) * SoundTuning.Gain(levels.Engine + levels.Load * _load);
                engine.Pitch = pitch;
                engine.Set("Dull", dull);
                engine.Start();
            }

            // (Its compressor while it pumps (and the camera's in reach), with its engine's speed (an EMD's is driven off it). As it stops
            // pumping, or the camera goes out of reach, it's let go to die away (its event's release), still placed on it with the other
            // tails: never cut. As it stops pumping in reach, it unloads with a blast.)
            if (_compressing && !car.Compressing && distance <= CompressorReach)
                sounds.Once(Path("CompressorStop"), At("Compressor"), velocity, SoundTuning.Gain(levels.Compressor), dull);
            _compressing = car.Compressing;
            var pumping = car.Compressing && distance <= CompressorReach * (_compressor is null ? 1.0 : LetGo);
            if (_compressor is not null && !pumping)
            {
                _compressor.Stop();
                _tails.Add((_compressor, "Compressor"));
                _compressor = null;
            }

            if (pumping && (_compressor ??= Emitter.Make(Path("Compressor"))) is { } compressor)
            {
                compressor.Place(At("Compressor"), velocity, f, u);
                compressor.Volume = SoundTuning.Gain(levels.Compressor);
                compressor.Set("RPM", (float)systems.Rpm);
                compressor.Set("Dull", dull);
                compressor.Start();
            }


            // (Its radiator fans while any turn (if its set has them: Run8's GE's have none), with its engine's speed; its dynamic
            // brake's blowers as it brakes.)
            if (Keep(ref _fan, running && systems.FansOn > 0, distance, FanReach, Path("Fan")) is { } fan)
            {
                fan.Place(At("Fan1"), velocity, f, u);
                fan.Set("RPM", (float)systems.Rpm);
                fan.Pitch = pitch;
                fan.Volume = SoundTuning.Gain(levels.Fan);
                fan.Set("Dull", dull);
                fan.Start();
            }

            // (Its head end power's hum while it gives the train power (if its set has one), with its engine's speed, as loud as its engine's
            // set is.)
            if (Keep(ref _hep, running && systems.Hep, distance, HepReach, Path("Hep")) is { } hep)
            {
                hep.Place(At("Hep"), velocity, f, u);
                hep.Set("RPM", (float)systems.Rpm);
                hep.Pitch = pitch;
                hep.Volume = SoundTuning.Gain(levels.Engine);
                hep.Set("Dull", dull);
                hep.Start();
            }

            // (Its blowers driven by the current its grids take, as Run8's are: the brake's effort as a share of its most, which its
            // handle sets but falls away at low speed (as Train has it: its most from DynamicFull up, its grids' power over its speed);
            // on a GE, its own floor on top while it's in dynamic, as Run8's. Spun up and down to it at their own pace, so they don't
            // jump with the brake and run down as it's let off or the train stops, rather than cutting out.)
            var inDynamic = car.DynamicLoad > 0.01 || car.DynamicSetup > 0.0;
            var mps = Math.Abs(speed);
            var effort = car.Def.DynamicEffort > 0.0
                ? Math.Min(car.Def.DynamicEffort * Math.Min(mps / Math.Max(car.Def.DynamicFull, 0.1), 1.0), car.Def.DynamicPower / Math.Max(mps, 0.1))
                    / car.Def.DynamicEffort * car.DynamicLoad
                : 0.0;
            var ge = car.Def.Sounds.Engine is "7FDL16" or "P42" or "P42NM" or "GEVO" or "GEVOMLW";
            var floor = tune.Floor + _floorShare * tune.FloorSpread;
            var wanted = inDynamic ? Math.Clamp(effort + (ge ? floor : 0.0), 0.0, 1.0) : 0.0;
            _blower += Math.Clamp(wanted - _blower, -tune.BlowerDown * dt, tune.BlowerUp * dt);
            var braking = _blower > 0.002;
            var grids = (float)_blower;
            if (Keep(ref _dynamic, braking, distance, DynamicReach, Path("Dynamic")) is { } dynamic)
            {
                dynamic.Place(At("Dynamic"), velocity, f, u);
                dynamic.Set("Load", grids);
                dynamic.Pitch = pitch;
                dynamic.Volume = SoundTuning.Gain(levels.Blower);
                dynamic.Set("Dull", dull);
                dynamic.Start();
            }

            if (Keep(ref _dynamic2, braking && car.Def.Sounds.Blowers > 1, distance, DynamicReach, Path("Dynamic")) is { } dynamic2)
            {
                dynamic2.Place(At("Dynamic2"), velocity, f, u);
                dynamic2.Set("Load", grids);
                dynamic2.Pitch = pitch;
                dynamic2.Volume = SoundTuning.Gain(levels.Blower);
                dynamic2.Set("Dull", dull);
                dynamic2.Start();
            }

            // (Its horn while it's blown and its bell while it rings, each its own recording (Vehicle.xml Sounds Horn, Bell), as Run8's: let go,
            // a horn plays its own tail and a bell rings out the pass it's on, then each is done.)
            var (hornName, bellName) = (car.HornSound, car.BellSound);
            if (hornName != _hornName && _horn is not null)
                Blow(ref _horn, false, true, "", "Horn", true);
            if (bellName != _bellName && _bell is not null)
                Blow(ref _bell, false, true, "", "Bell", true);
            (_hornName, _bellName) = (hornName, bellName);
            Blow(ref _horn, horning, distance <= HornReach, $"event:/Horns/{hornName}", "Horn", hornName.Length > 0);
            Blow(ref _bell, ringing, distance <= BellReach, $"event:/Bells/{bellName}", "Bell", bellName.Length > 0);
            if (_horn is not null)
                Sound(_horn, At("Horn"), SoundTuning.Gain(levels.Horn));
            if (_bell is not null)
                Sound(_bell, At("Bell"), SoundTuning.Gain(levels.Bell));
            for (var k = _tails.Count - 1; k >= 0; k--)
            {
                if (!_tails[k].Emitter.Playing)
                {
                    _tails[k].Emitter.Dispose();
                    _tails.RemoveAt(k);
                }
                else
                    _tails[k].Emitter.Place(At(_tails[k].At), velocity, f, u);
            }

            void Sound(Emitter emitter, float3 at, float volume)
            {
                emitter.Place(at, velocity, f, u);
                emitter.Volume = volume;
                emitter.Set("Dull", dull);
                emitter.Start();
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
                    motor.Volume = SoundTuning.Gain(levels.Motors);
                    motor.Set("Dull", dull);
                    motor.Start();
                }
        }

        /// A horn or a bell: made as it's wanted within reach (its parameter up before it starts), and let go as it stops being wanted
        /// (its parameter down: it sounds out its tail among the tails) or the camera's left its reach.
        private void Blow(ref Emitter? emitter, bool wanted, bool near, string path, string parameter, bool has)
        {
            if (wanted && near && has && emitter is null && Emitter.Make(path) is { } made)
            {
                made.Set(parameter, 1f);
                emitter = made;
            }

            if (emitter is null || (wanted && near))
                return;
            emitter.Set(parameter, 0f);
            if (near)
                _tails.Add((emitter, parameter));
            else
                emitter.Dispose();
            emitter = null;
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
            foreach (var emitter in new[] { _start, _shutdown, _engine, _compressor, _fan, _hep, _dynamic, _dynamic2, _frontMotor, _rearMotor, _horn, _bell })
                emitter?.Dispose();
            (_start, _shutdown, _engine, _compressor, _fan, _hep, _dynamic, _dynamic2, _frontMotor, _rearMotor, _horn, _bell) = (null, null, null, null, null, null, null, null, null, null, null, null);
            foreach (var (tail, _) in _tails)
                tail.Dispose();
            _tails.Clear();
        }
    }
}
