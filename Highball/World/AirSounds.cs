using Highball.Sim;
using RailWerkz.Core.Audio;

namespace Highball.World;

/// The air brake's sounds (the Air bank: Tools/Audio/Project/air.js), heard from the camera, from the air as each train's copy runs it
/// (AirBrake: the host's, or a joined player's own). Looped, as loud as the air going out: the lead's brake valve exhausting the pipe
/// for a reduction, or venting it in emergency (Exhaust, at the lead unit); an open angle cock with no hose on it venting (Bleed, at its
/// car). Once: a brake valve or a car's control valve going into emergency (Emergency, at it: down a train, one after another as its
/// pipe empties); a brake cylinder let off (ReleaseCar, an engine's ReleaseLoco), not within Again of the last. Only within Reach.
public sealed class AirSounds : IDisposable
{
    private const string Bank = "Air";

    /// How far they're heard (metres); how loud a loop must be to start, and how quiet to stop; how fast a cylinder must fall to be
    /// heard let off (psi a second, eased over FallEase seconds: a joined player's snapshot putting it right isn't taken for it) and
    /// from how full at least (psi), and how soon a car's heard let off again (seconds).
    private const double Reach = 400.0, StartAt = 0.03, StopAt = 0.015, Falling = 2.5, FallEase = 0.3, FullFrom = 8.0, Again = 4.0;

    /// Each car's air as it last was (keyed by the car): its control valve, its cylinder, and how long since it was heard let off.
    private sealed class Last
    {
        public BrakeValve Valve;
        public double Cylinder;
        public double Fall;
        public double Peak;
        public double Since = Again;
        public bool Seen;
    }

    private readonly Dictionary<TrainCar, Last> _last = [];
    private readonly Dictionary<object, Emitter> _loops = [];
    private readonly HashSet<object> _looping = [];
    private readonly List<Emitter> _tails = [];
    private bool _bank;

    /// Brought up to date for this frame (the trains' poses, the simulation, the ground, the camera in world metres, dt seconds).
    public void Update(IReadOnlyList<VehiclePose> poses, Simulation simulation, TerrainSource source, (double X, double Y, double Z) camera, float dt)
    {
        if (!_bank)
        {
            AudioEngine.LoadBank(Bank);
            _bank = true;
        }

        foreach (var last in _last.Values)
            last.Seen = false;
        _looping.Clear();
        var trains = new Dictionary<int, Train>(simulation.Trains.Count);
        foreach (var train in simulation.Trains)
            trains[train.Id] = train;

        foreach (var pose in poses)
        {
            if (!trains.TryGetValue((int)(pose.Key / TrainPoses.KeysPerTrain), out var train) || (int)(pose.Key % TrainPoses.KeysPerTrain) is var index && index >= train.Cars.Count)
                continue;
            var (wx, wz) = source.FromRoute((pose.Body.At.X, pose.Body.At.Z));
            var at = new float3((float)(wx - camera.X), (float)(pose.Body.At.Y + 1.0 - camera.Y), (float)(wz - camera.Z));
            var distance = Math.Sqrt(at.X * at.X + at.Y * at.Y + at.Z * at.Z);
            if (distance > Reach)
                continue;
            var car = train.Cars[index];
            var dull = SoundTuning.Current.Dull(distance);

            // (The lead's brake valve letting the pipe out; an open cock venting it.)
            if (index == train.LeadUnit)
                Loop(train, "event:/Air/Exhaust", Math.Max(train.Air.LeadExhaust / AirBrake.ExhaustLoudest, train.Air.LeadDump / AirBrake.DumpLoudest), at, dull);
            if (index < train.Air.Bleeding.Length)
                Loop(car, "event:/Air/Bleed", train.Air.Bleeding[index] / AirBrake.BleedLoudest, at, dull);

            // (Its control valve gone into emergency; its cylinder let off.)
            if (!_last.TryGetValue(car, out var last))
            {
                _last[car] = new Last { Valve = car.Valve, Cylinder = car.Cylinder, Seen = true };
                continue;
            }

            last.Seen = true;
            last.Since += dt;
            if (car.Valve == BrakeValve.Emergency && last.Valve != BrakeValve.Emergency)
                Once("event:/Air/Emergency", at, index == train.LeadUnit ? 1f : 0.7f, dull);
            if (dt > 0f)
                last.Fall += ((last.Cylinder - car.Cylinder) / dt - last.Fall) * (1.0 - Math.Exp(-dt / FallEase));
            last.Peak = last.Fall > 0.0 ? Math.Max(last.Peak, last.Cylinder) : car.Cylinder;
            if (last.Peak >= FullFrom && last.Fall >= Falling && last.Since >= Again)
            {
                last.Since = 0.0;
                Once(car.IsLocomotive ? "event:/Air/ReleaseLoco" : "event:/Air/ReleaseCar", at, (float)Math.Clamp(0.4 + last.Peak / 64.0 * 0.6, 0.4, 1.0), dull);
            }

            (last.Valve, last.Cylinder) = (car.Valve, car.Cylinder);
        }

        foreach (var gone in _last.Where(kv => !kv.Value.Seen).Select(kv => kv.Key).ToList())
            _last.Remove(gone);
        foreach (var key in _loops.Keys.Where(k => !_looping.Contains(k)).ToList())
            Let(key);
        for (var k = _tails.Count - 1; k >= 0; k--)
            if (!_tails[k].Playing)
            {
                _tails[k].Dispose();
                _tails.RemoveAt(k);
            }
    }

    /// A loop (by what it's of) kept going as loud as asked (a share), where asked: started once it's loud enough, let go once it's
    /// quiet enough.
    private void Loop(object of, string path, double loud, float3 at, float dull)
    {
        var playing = _loops.TryGetValue(of, out var emitter);
        if (loud < (playing ? StopAt : StartAt))
            return;
        if (!playing)
        {
            if (Emitter.Make(path) is not { } made)
                return;
            _loops[of] = emitter = made;
        }

        _looping.Add(of);
        emitter!.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        emitter.Volume = (float)Math.Clamp(loud, 0.0, 1.0);
        emitter.Set("Dull", dull);
        emitter.Start();
    }

    private void Let(object of)
    {
        _loops[of].Stop();
        _tails.Add(_loops[of]);
        _loops.Remove(of);
    }

    private void Once(string path, float3 at, float volume, float dull)
    {
        if (Emitter.Make(path) is not { } emitter)
            return;
        emitter.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        emitter.Volume = volume;
        emitter.Set("Dull", dull);
        emitter.Start();
        _tails.Add(emitter);
    }

    public void Dispose()
    {
        foreach (var emitter in _loops.Values.Concat(_tails))
            emitter.Dispose();
        _loops.Clear();
        _tails.Clear();
        _last.Clear();
    }
}
