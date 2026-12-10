using RailWerkz.Core.Logging;
using Studio = FMOD.Studio;

namespace RailWerkz.Core.Audio;

/// Sound over FMOD Studio (Vendor/Fmod): the banks built from our FMOD project (Content/Audio/Project, built into Content/Audio/Banks),
/// their events played once (the interface's) or held at places in the world (Emitter), and the music. Its buses (Music, Effects, Voice,
/// Interface, under the master) follow the volume settings. FMOD mixes on its own thread, and a thread of ours keeps it fed (so the
/// music plays on through anything that holds the frame up: the GPU starting, a world opening). 3D sound is heard from the camera,
/// which is always at the middle: emitters are placed from it (camera-relative, so a big map's coordinates never lose precision), in
/// metres, right-handed as the world is.
public static class AudioEngine
{
    private static Studio.System _studio;
    private static FMOD.System _core;

    public static bool Available { get; private set; }

    /// The banks loaded (by name), each event's description once looked up (by path; a missing one as invalid).
    private static readonly Dictionary<string, Studio.Bank> Banks = [];
    private static readonly Dictionary<string, Studio.EventDescription> Events = [];
    private static readonly object Gate = new();

    private static Studio.Bus _master, _music, _effects, _voice, _interface;

    /// The music playing (its instance and which track), and those fading out (each with its volume and how fast it's falling a second).
    private static Studio.EventInstance _track;
    private static MusicTrack _playing;

    /// The music playing's volume as it fades in (1 once it's in), and how fast it's rising a second.
    private static float _trackVolume = 1f, _trackRise;

    /// How long the music playing is (milliseconds; 0: not known), for a track that crossfades into itself at its end (Music.Track Crossfade).
    private static int _trackLength;
    private static readonly List<(Studio.EventInstance Instance, float Volume, float Rate)> Fading = [];
    private static readonly System.Diagnostics.Stopwatch Clock = new();
    private static double _last;

    /// Our thread feeding FMOD (Studio's update) while the game runs.
    private static Thread? _pump;
    private static volatile bool _pumping;

    /// The banks every screen wants, loaded at the start (the rest are loaded as what needs them comes: LoadBank).
    private static readonly string[] StartBanks = ["Master", "Master.strings", "Music", "UI"];

    /// The interface's share of the effects volume.
    private const float InterfaceShare = 0.8f;

    public static bool Init()
    {
        try
        {
            Check(Studio.System.create(out _studio), "create");
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            Log.Warn($"No sound: FMOD's libraries can't be loaded ({e.Message})");
            return false;
        }

        _studio.getCoreSystem(out _core);
        var result = _studio.initialize(1024, Studio.INITFLAGS.NORMAL, FMOD.INITFLAGS._3D_RIGHTHANDED, IntPtr.Zero);
        if (result != FMOD.RESULT.OK)
        {
            Log.Warn($"No sound: {FMOD.Error.String(result)}");
            _studio.release();
            return false;
        }

        _core.set3DSettings(DopplerScale, 1f, 1f);
        Available = true;
        foreach (var bank in StartBanks)
            LoadBank(bank, wait: true);
        _studio.getBus("bus:/", out _master);
        _studio.getBus("bus:/Music", out _music);
        _studio.getBus("bus:/Effects", out _effects);
        _studio.getBus("bus:/Voice", out _voice);
        _studio.getBus("bus:/Interface", out _interface);
        Volumes();
        Bass();
        _studio.update();

        Clock.Start();
        _pumping = true;
        _pump = new Thread(Pump) { IsBackground = true, Name = "Audio" };
        _pump.Start();
        _core.getDriverInfo(0, out string driver, 256, out _, out _, out _, out _);
        Log.Info($"Audio: FMOD, {driver}");
        return true;
    }

    /// The world's sounds' bass lifted a little (a low shelf on the Effects bus, under BassFrequency by BassGain dB): fuller, the
    /// interface and the music as they are.
    private const float BassFrequency = 120f, BassGain = 3f;

    private static void Bass()
    {
        if (_effects.lockChannelGroup() != FMOD.RESULT.OK)
            return;
        _studio.flushCommands();
        if (_effects.getChannelGroup(out var group) != FMOD.RESULT.OK || _core.createDSPByType(FMOD.DSP_TYPE.MULTIBAND_EQ, out var eq) != FMOD.RESULT.OK)
        {
            Log.Warn("Audio: no bass shelf on the Effects bus");
            return;
        }

        eq.setParameterInt((int)FMOD.DSP_MULTIBAND_EQ.A_FILTER, (int)FMOD.DSP_MULTIBAND_EQ_FILTER_TYPE.LOWSHELF);
        eq.setParameterFloat((int)FMOD.DSP_MULTIBAND_EQ.A_FREQUENCY, BassFrequency);
        eq.setParameterFloat((int)FMOD.DSP_MULTIBAND_EQ.A_Q, 0.707f);
        eq.setParameterFloat((int)FMOD.DSP_MULTIBAND_EQ.A_GAIN, BassGain);
        if (group.addDSP(FMOD.CHANNELCONTROL_DSP_INDEX.TAIL, eq) is var added && added != FMOD.RESULT.OK)
            Log.Warn($"Audio: no bass shelf on the Effects bus ({FMOD.Error.String(added)})");
    }

    /// A bank from Content/Audio/Banks loaded (once), waiting for it or not (then loading off the frame); whether it's there.
    public static bool LoadBank(string name, bool wait = false)
    {
        if (!Available)
            return false;
        lock (Gate)
        {
            if (Banks.ContainsKey(name))
                return true;
            var path = BankFile(name);
            if (path is null)
            {
                Log.Warn($"Audio: no bank {name}");
                return false;
            }

            var result = _studio.loadBankFile(path, wait ? Studio.LOAD_BANK_FLAGS.NORMAL : Studio.LOAD_BANK_FLAGS.NONBLOCKING, out var bank);
            if (result != FMOD.RESULT.OK)
            {
                Log.Warn($"Audio: bank {name}: {FMOD.Error.String(result)}");
                return false;
            }

            Banks[name] = bank;
            Events.Clear();
            return true;
        }
    }

    /// Every event's name in a bank (loaded first, if it isn't) under a folder (event:/Horns/: AC5, P3...), in order.
    public static IReadOnlyList<string> EventNames(string bank, string folder)
    {
        if (!Available || !LoadBank(bank, wait: true))
            return [];
        lock (Gate)
        {
            if (!Banks.TryGetValue(bank, out var loaded))
                return [];
            // (A bank asked for earlier without waiting may still be loading.)
            loaded.getLoadingState(out var state);
            if (state == Studio.LOADING_STATE.LOADING)
                _studio.flushCommands();
            if (loaded.getEventList(out var events) != FMOD.RESULT.OK)
                return [];
            var names = new List<string>();
            foreach (var e in events)
                if (e.getPath(out var path) == FMOD.RESULT.OK && path.StartsWith(folder, StringComparison.Ordinal))
                    names.Add(path[folder.Length..]);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
    }

    /// A bank's file: in Banks, or in the folder FMOD builds its desktop banks into under it.
    private static string? BankFile(string name)
    {
        foreach (var folder in (ReadOnlySpan<string>)["Banks", "Banks/Desktop"])
        {
            var path = IO.ContentPath.Audio(Path.Combine(folder, name + ".bank"));
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    /// An event's description by its path (event:/UI/Click), if a bank loaded has it.
    internal static Studio.EventDescription? Event(string path)
    {
        if (!Available)
            return null;
        lock (Gate)
        {
            // (One not found isn't kept: its bank may still be loading.)
            if (!Events.TryGetValue(path, out var description) && _studio.getEvent(path, out description) == FMOD.RESULT.OK && description.isValid())
                Events[path] = description;
            return description.isValid() ? description : null;
        }
    }

    /// An event played once, as it is (not placed in the world), at a volume and pitch.
    public static void Play(string path, float volume = 1f, float pitch = 1f)
    {
        if (Event(path) is not { } description || description.createInstance(out var instance) != FMOD.RESULT.OK)
            return;
        instance.setVolume(volume);
        instance.setPitch(pitch);
        instance.start();
        instance.release();
    }

    /// How long an event plays (seconds), if a bank loaded has it and it has a length.
    public static double? Length(string path) =>
        Event(path) is { } description && description.getLength(out var ms) == FMOD.RESULT.OK && ms > 0 ? ms / 1000.0 : null;

    /// The world's sounds (the Effects bus: engines, crossings and the rest) held where they are while a game's paused, or let go on.
    public static void PauseWorld(bool paused)
    {
        if (!Available)
            return;
        lock (Gate)
            _effects.setPaused(paused);
    }

    /// Fades to a track (None for silence). Asking for the one already playing carries on with it.
    public static void PlayMusic(MusicTrack track)
    {
        if (!Available)
            return;
        lock (Gate)
        {
            if (track == _playing)
                return;
            var old = Music.For(_playing);
            if (_track.isValid())
            {
                _track.getVolume(out var volume);
                Fading.Add((_track, volume, 1f / MathF.Max(old.FadeOut, 0.01f)));
                _track = default;
            }

            _playing = track;
            var next = Music.For(track);
            if (next.Event is not { } path || Event(path) is not { } description || description.createInstance(out _track) != FMOD.RESULT.OK)
                return;
            if (next.RandomStart && description.getLength(out var ms) == FMOD.RESULT.OK)
            {
                var room = Math.Max(ms - (int)(Music.RandomRoom * 1000.0), 0);
                _track.setTimelinePosition(room > 0 ? Random.Shared.Next(room) : 0);
            }

            _trackLength = description.getLength(out var length) == FMOD.RESULT.OK ? length : 0;
            (_trackVolume, _trackRise) = next.FadeIn > 0f ? (0f, 1f / next.FadeIn) : (1f, 0f);
            _track.setVolume(_trackVolume);
            _track.start();
        }
    }

    /// The music playing, if it crossfades into itself, started again from its start as it nears its end: the one playing faded out over
    /// its Crossfade and the fresh one in over the same.
    private static void Loop()
    {
        var crossfade = Music.For(_playing).Crossfade;
        if (crossfade <= 0f || !_track.isValid() || _trackLength <= 0 || _track.getTimelinePosition(out var at) != FMOD.RESULT.OK
            || at < _trackLength - (int)(crossfade * 1000f) || _track.getDescription(out var description) != FMOD.RESULT.OK)
            return;
        _track.getVolume(out var volume);
        Fading.Add((_track, volume, 1f / crossfade));
        if (description.createInstance(out _track) != FMOD.RESULT.OK)
            return;
        (_trackVolume, _trackRise) = (0f, 1f / crossfade);
        _track.setVolume(0f);
        _track.start();
    }

    /// The camera, where 3D sound is heard from: its velocity (metres a second), and which way it faces and which way's up (unit
    /// vectors, world axes). Every frame the world's drawn.
    /// How much of a real Doppler shift's heard (1 as it would be: a train passing at speed bends its pitch further than the ear wants;
    /// Run8 has none).
    public const float DopplerScale = 0.2f;

    /// The world's sounds' level on top of their volume setting (a volume, 1 as made: the game's sound tuning).
    public static float WorldGain { get; set; } = 1f;

    /// How much of a real Doppler shift's heard (DopplerScale, unless it's tuned).
    public static float Doppler
    {
        set
        {
            if (Available)
                lock (Gate)
                    _core.set3DSettings(value, 1f, 1f);
        }
    }

    public static void Listen(float3 velocity, float3 forward, float3 up)
    {
        if (!Available)
            return;
        var attributes = new FMOD.ATTRIBUTES_3D { position = default, velocity = Vector(velocity), forward = Vector(forward), up = Vector(up) };
        _studio.setListenerAttributes(0, attributes);
    }

    internal static FMOD.VECTOR Vector(float3 v) => new() { x = v.X, y = v.Y, z = v.Z };

    /// Every frame: the volume settings put on the buses.
    public static void Update()
    {
        if (!Available)
            return;
        lock (Gate)
            Volumes();
    }

    /// The music fading in and out run on (on our thread, so it fades through anything holding the frame up).
    private static void Fade()
    {
        var now = Clock.Elapsed.TotalSeconds;
        var dt = (float)(now - _last);
        _last = now;
        lock (Gate)
        {
            Loop();
            if (_track.isValid() && _trackVolume < 1f)
            {
                _trackVolume = MathF.Min(_trackVolume + _trackRise * dt, 1f);
                _track.setVolume(_trackVolume);
            }

            for (var k = Fading.Count - 1; k >= 0; k--)
            {
                var (instance, volume, rate) = Fading[k];
                volume -= rate * dt;
                if (volume <= 0f)
                {
                    instance.stop(Studio.STOP_MODE.IMMEDIATE);
                    instance.release();
                    Fading.RemoveAt(k);
                }
                else
                {
                    instance.setVolume(volume);
                    Fading[k] = (instance, volume, rate);
                }
            }
        }
    }

    private static void Volumes()
    {
        var s = Settings.Settings.Current;
        Volume(_master, s.MasterVolume);
        Volume(_music, s.MusicVolume);
        Volume(_effects, s.EffectsVolume * WorldGain);
        Volume(_voice, s.VoiceVolume);
        Volume(_interface, s.EffectsVolume * InterfaceShare);
    }

    private static void Volume(Studio.Bus bus, float volume)
    {
        if (bus.isValid())
            bus.setVolume(volume);
    }

    /// FMOD fed while the game runs, the music's fades with it.
    private static void Pump()
    {
        while (_pumping)
        {
            Fade();
            _studio.update();
            Thread.Sleep(10);
        }
    }

    public static void Shutdown()
    {
        if (!Available)
            return;
        _pumping = false;
        _pump?.Join();
        Available = false;
        _studio.unloadAll();
        _studio.release();
        Banks.Clear();
        Events.Clear();
        Fading.Clear();
    }

    private static void Check(FMOD.RESULT result, string what)
    {
        if (result != FMOD.RESULT.OK)
            throw new InvalidOperationException($"FMOD {what}: {FMOD.Error.String(result)}");
    }
}
