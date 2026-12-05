using Highball.Sim;
using RailWerkz.Core.Audio;

namespace Highball.World;

/// The grade crossings' bells (the Crossings bank: Tools/Audio/Project/crossings.js), heard from the camera: each crossing with masts
/// rings while its warning's on (Sim's CrossingCircuits: the host's, or as its snapshots have it), from over the middle of it (the ground there), within
/// Reach; it rings out its last stroke as its warning goes off or the camera leaves.
public sealed class CrossingBells : IDisposable
{
    private const string Bank = "Crossings", Path = "event:/Crossings/Bell";

    /// How far a bell's heard (metres, as Run8's crossings are; let go a little further out than it's rung, so it doesn't flicker at the edge), and how high
    /// over the crossing it rings (its masts' bells).
    private const double Reach = 500.0, LetGo = 1.1, Height = 4.0;

    private readonly Dictionary<int, Emitter> _ringing = [];
    private readonly List<Emitter> _tails = [];
    private readonly HashSet<int> _seen = [];
    private bool _bank;

    /// Brought up to date for this frame (the simulation, the ground, the camera in world metres).
    public void Update(Simulation simulation, TerrainSource source, (double X, double Y, double Z) camera)
    {
        _seen.Clear();
        var objects = simulation.Railway.Network.Objects;
        foreach (var (id, warning) in simulation.Crossings.Warnings)
        {
            if (!warning.On || !objects.TryGetValue(id, out var crossing) || !Crossings.HasMasts(crossing))
                continue;
            var (wx, wz) = source.FromRoute((crossing.X, crossing.Z));
            var at = new float3((float)(wx - camera.X), (float)(source.HeightAt(wx, wz) + Height - camera.Y), (float)(wz - camera.Z));
            var distance = Math.Sqrt(at.X * at.X + at.Y * at.Y + at.Z * at.Z);
            if (distance > Reach * (_ringing.ContainsKey(id) ? LetGo : 1.0))
                continue;
            if (!_ringing.TryGetValue(id, out var bell))
            {
                if (!_bank)
                {
                    AudioEngine.LoadBank(Bank);
                    _bank = true;
                }

                if (Emitter.Make(Path) is not { } made)
                    continue;
                _ringing[id] = bell = made;
            }

            _seen.Add(id);
            bell.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
            bell.Set("Dull", SoundTuning.Current.Dull(distance));
            bell.Start();
        }

        foreach (var id in _ringing.Keys.Where(id => !_seen.Contains(id)).ToList())
        {
            _ringing[id].Stop();
            _tails.Add(_ringing[id]);
            _ringing.Remove(id);
        }

        for (var k = _tails.Count - 1; k >= 0; k--)
            if (!_tails[k].Playing)
            {
                _tails[k].Dispose();
                _tails.RemoveAt(k);
            }
    }

    public void Dispose()
    {
        foreach (var bell in _ringing.Values.Concat(_tails))
            bell.Dispose();
        _ringing.Clear();
        _tails.Clear();
    }
}
