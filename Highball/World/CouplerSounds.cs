using Highball.Sim;
using RailWerkz.Core.Audio;

namespace Highball.World;

/// The couplings' sounds (the Couplers bank: Tools/Audio/Project/couplers.js), heard from the camera, as v2's SlackSound played them.
/// Each coupling's slack is bunched, loose or stretched (its stretch past its knuckles' play, either way; loose again inside
/// LooseShare of it). Bunching, it plays by how fast it closed: Buff, SlackRunInGentle, SlackRunIn or SlackBunch, harder in turn.
/// Stretching (coupled), Stretch or SlackStretch. Volume follows how hard it was, and each plays a little higher or lower at random.
/// No coupling plays again within Rest of its last, nor under Quiet. Two trains coupling (Simulation.Coupling), or a coupling's
/// knuckles meeting again, play Couple; its pin lifted, Uncouple. Each is placed where the coupling is (the car ahead's coupler head)
/// and played once, within Reach of the camera.
public sealed class CouplerSounds : IDisposable
{
    private const string Bank = "Couplers";

    /// How far they're heard (metres); how soon a coupling may sound again (seconds); the slowest closing or opening that sounds
    /// (metres a second), and how fast is hardest; how far inside its play a coupling's slack must come to be loose again.
    private const double Reach = 700.0, Rest = 0.5, Quiet = 0.04, Hardest = 1.1, LooseShare = 0.8;

    /// Each coupling's slack as it last was (keyed by the car ahead of it): which way it's taken up (-1 bunched, 0 loose, +1 stretched),
    /// how fast it was closing or opening (metres a second, + apart), how long since it sounded, the car behind it then, and whether
    /// its knuckles were locked.
    private sealed class Slack
    {
        public int Taken;
        public double Rate;
        public double Since = Rest;
        public TrainCar? Behind;
        public bool Coupled = true;
        public bool Seen;
    }

    private readonly Dictionary<TrainCar, Slack> _slack = [];
    private readonly List<Emitter> _playing = [];
    private readonly Queue<(Train Train, int Coupling)> _joined = new();
    private readonly Random _random = new();
    private Simulation? _following;
    private bool _bank;

    /// Brought up to date for this frame (the trains' poses, the simulation, the ground, the camera in world metres, dt seconds).
    public void Update(IReadOnlyList<VehiclePose> poses, Simulation simulation, TerrainSource source, (double X, double Y, double Z) camera, float dt)
    {
        if (!ReferenceEquals(_following, simulation))
        {
            if (_following is not null)
                _following.Coupling -= Joined;
            (_following = simulation).Coupling += Joined;
            _slack.Clear();
        }

        if (!_bank)
        {
            AudioEngine.LoadBank(Bank);
            _bank = true;
        }

        foreach (var slack in _slack.Values)
            slack.Seen = false;
        var poseOf = new Dictionary<long, VehiclePose>(poses.Count);
        foreach (var pose in poses)
            poseOf[pose.Key] = pose;

        // (Where a coupling is from the camera (the car ahead's head towards it), and how far; none if it isn't drawn.)
        (float3 At, double Distance)? Place(Train train, int k)
        {
            if (!poseOf.TryGetValue(train.Id * TrainPoses.KeysPerTrain + k, out var pose))
                return null;
            var head = train.Cars[k].Facing > 0 ? pose.RearCoupler : pose.FrontCoupler;
            var (wx, wz) = source.FromRoute((head.At.X, head.At.Z));
            var at = new float3((float)(wx - camera.X), (float)(head.At.Y - camera.Y), (float)(wz - camera.Z));
            return (at, Math.Sqrt(at.X * at.X + at.Y * at.Y + at.Z * at.Z));
        }

        void Play(string name, Train train, int k, double hard)
        {
            if (Place(train, k) is not var (at, distance) || distance > Reach || Emitter.Make($"event:/Couplers/{name}") is not { } emitter)
                return;
            emitter.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
            emitter.Volume = (float)(0.35 + 0.65 * Math.Sqrt(Math.Clamp(hard, 0.0, 1.0)));
            emitter.Pitch = 0.94f + 0.12f * (float)_random.NextDouble();
            emitter.Set("Dull", SoundTuning.Current.Dull(distance));
            emitter.Start();
            _playing.Add(emitter);
        }

        while (_joined.TryDequeue(out var joined))
            if (simulation.Trains.Contains(joined.Train) && joined.Coupling < joined.Train.Coupled.Length)
                Play("Couple", joined.Train, joined.Coupling, 0.5);

        foreach (var train in simulation.Trains)
            for (var k = 0; k < train.Coupled.Length; k++)
            {
                var (ahead, behind) = (train.Cars[k], train.Cars[k + 1]);
                var extension = train.Extension[k];
                var rate = train.Velocity[k] - train.Velocity[k + 1];
                var taken = extension > Train.FreeSlack ? 1 : extension < -Train.FreeSlack ? -1 : 0;
                if (!_slack.TryGetValue(ahead, out var slack) || slack.Behind != behind)
                {
                    _slack[ahead] = new Slack { Taken = taken, Rate = rate, Behind = behind, Coupled = train.Coupled[k], Seen = true };
                    continue;
                }

                slack.Seen = true;
                slack.Since += dt;
                if (train.Coupled[k] != slack.Coupled)
                {
                    Play(train.Coupled[k] ? "Couple" : "Uncouple", train, k, 0.5);
                    slack.Coupled = train.Coupled[k];
                }

                if (taken == 0)
                {
                    if (Math.Abs(extension) < Train.FreeSlack * LooseShare)
                        slack.Taken = 0;
                }
                else if (taken != slack.Taken)
                {
                    slack.Taken = taken;
                    var speed = Math.Abs(slack.Rate);
                    if (slack.Since >= Rest && speed >= Quiet && (taken < 0 || train.Coupled[k]))
                    {
                        slack.Since = 0.0;
                        var hard = (speed - Quiet) / (Hardest - Quiet);
                        var name = taken < 0
                            ? speed < 0.12 ? "Buff" : speed < 0.45 ? "SlackRunInGentle" : speed < Hardest ? "SlackRunIn" : "SlackBunch"
                            : speed < 0.45 ? "Stretch" : "SlackStretch";
                        Play(name, train, k, hard);
                    }
                }

                slack.Rate = rate;
            }

        foreach (var gone in _slack.Where(kv => !kv.Value.Seen).Select(kv => kv.Key).ToList())
            _slack.Remove(gone);
        for (var k = _playing.Count - 1; k >= 0; k--)
            if (!_playing[k].Playing)
            {
                _playing[k].Dispose();
                _playing.RemoveAt(k);
            }
    }

    private void Joined(Train train, int coupling) => _joined.Enqueue((train, coupling));

    public void Dispose()
    {
        if (_following is not null)
            _following.Coupling -= Joined;
        foreach (var emitter in _playing)
            emitter.Dispose();
        _playing.Clear();
    }
}
