using Studio = FMOD.Studio;

namespace RailWerkz.Core.Audio;

/// One event held at a place in the world (an engine, a truck, a horn): placed each frame from the camera (AudioEngine.Listen),
/// its parameters set as what it follows changes, let go when it's out of reach (Dispose). None if no bank loaded has its event. As
/// Run8's, how loud it is and how it falls off with distance are its event's own; whether it's heard from inside a cab is every
/// emitter's alike (Cab).
public sealed class Emitter : IDisposable
{
    private Studio.EventInstance _instance;
    private readonly Studio.EventDescription _description;
    private readonly Dictionary<string, Studio.PARAMETER_ID> _parameters = [];

    /// Every emitter there is (made and not yet let go), and how far the camera's inside a cab (0 out, 1 in: every event's Cab).
    private static readonly List<Emitter> All = [];
    private static float _cab;

    /// How much of being inside a cab it's heard with (0 none to 1 all: its event's Cab muffling and level down that far along).
    private float _cabShare = 1f;

    private Emitter(Studio.EventDescription description, Studio.EventInstance instance)
    {
        (_description, _instance) = (description, instance);
        All.Add(this);
        Set("Cab", _cab);
    }

    /// How much of being inside a cab it's heard with (1, as made: all of it; less, less muffled and quieter in there).
    public float CabShare
    {
        set
        {
            if (value == _cabShare)
                return;
            _cabShare = value;
            Set("Cab", _cab * value);
        }
    }

    /// How far the camera's inside a shut cab (0 out, or its windows and door open; 1 in, all shut: every emitter heard from in there
    /// that far, as Run8's InsideCab has them).
    public static float Cab
    {
        set
        {
            var cab = Math.Clamp(value, 0f, 1f);
            if (cab == _cab)
                return;
            _cab = cab;
            foreach (var emitter in All)
                emitter.Set("Cab", cab * emitter._cabShare);
        }
    }

    /// An emitter of an event (by its path), not yet started.
    public static Emitter? Make(string path) =>
        AudioEngine.Event(path) is { } description && description.createInstance(out var instance) == FMOD.RESULT.OK ? new Emitter(description, instance) : null;

    /// Where it is from the camera (metres), how fast it's going (metres a second; for Doppler), and which way it faces and which way's
    /// up (unit vectors, world axes).
    public void Place(float3 at, float3 velocity, float3 forward, float3 up) =>
        _instance.set3DAttributes(new FMOD.ATTRIBUTES_3D
        {
            position = AudioEngine.Vector(at), velocity = AudioEngine.Vector(velocity), forward = AudioEngine.Vector(forward), up = AudioEngine.Vector(up),
        });

    /// One of its parameters set (by name; one its event doesn't have is let be).
    public void Set(string parameter, float value)
    {
        if (!_parameters.TryGetValue(parameter, out var id))
        {
            id = _description.getParameterDescriptionByName(parameter, out var found) == FMOD.RESULT.OK ? found.id : default;
            _parameters[parameter] = id;
        }

        if (id.data1 != 0 || id.data2 != 0)
            _instance.setParameterByID(id, value);
    }

    /// How high it's played (1 as its event has it: a unit's own small difference from others of its kind).
    public float Pitch
    {
        set => _instance.setPitch(value);
    }

    /// How loud it's played (1 as its event has it, down to 0: a crossfade's share).
    public float Volume
    {
        set => _instance.setVolume(value);
    }

    /// Started (once: again does nothing till it's stopped).
    public void Start()
    {
        if (_started)
            return;
        _instance.start();
        _started = true;
    }

    private bool _started;

    /// Stopped: letting its event's own tail play out (a horn's end, a compressor unloading), or at once.
    public void Stop(bool tail = true)
    {
        _instance.stop(tail ? Studio.STOP_MODE.ALLOWFADEOUT : Studio.STOP_MODE.IMMEDIATE);
        _started = false;
    }

    /// Whether it's sounding (started, and not yet finished its tail).
    public bool Playing => _instance.getPlaybackState(out var state) == FMOD.RESULT.OK && state != Studio.PLAYBACK_STATE.STOPPED;

    public void Dispose()
    {
        All.Remove(this);
        if (!_instance.isValid())
            return;
        _instance.stop(Studio.STOP_MODE.ALLOWFADEOUT);
        _instance.release();
        _instance = default;
    }
}
