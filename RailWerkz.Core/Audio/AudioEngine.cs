using System.Runtime.InteropServices;
using Brutal.OpenAlApi;
using RailWerkz.Core.Logging;

namespace RailWerkz.Core.Audio;

public enum AudioCategory { Effects, Voice, Interface, Music }

/// Sound over OpenAL (Brutal.OpenAl): named sounds played once on a pool of voices, each turned up or down by its category's volume
/// setting, and the music, streamed from its files on a thread of its own (so it plays on through anything that holds the frame up: the
/// GPU starting, a world opening).
public static class AudioEngine
{
    private struct Voice
    {
        public AlSource Source;
        public AudioCategory Category;
        public float Volume;
    }

    private const int VoiceCount = 16;
    private const int StreamBuffers = 4;
    private const int StreamFrames = 8192;

    private static Device? _device;
    private static Context? _context;
    private static readonly Dictionary<string, AlBuffer> Sounds = [];
    private static readonly Voice[] Voices = new Voice[VoiceCount];
    private static int _next;

    private static AlSource _music;

    /// The music's thread, and what keeps it and the frame from the music player at once.
    private static Thread? _feeder;
    private static volatile bool _feeding;
    private static readonly object Gate = new();
    private static readonly AlBuffer[] MusicBuffers = new AlBuffer[StreamBuffers];
    private static readonly short[] MusicScratch = new short[StreamFrames * 2];
    private static readonly MusicStream MusicPlayer = new();

    public static bool Available { get; private set; }

    public static bool Init()
    {
        try
        {
            _device = Alc.OpenDevice();
            _context = _device.CreateContext();
            _context.MakeCurrent();
        }
        catch (Exception e)
        {
            Log.Warn($"No audio device: {e.Message}");
            return false;
        }

        for (var i = 0; i < VoiceCount; i++)
        {
            Voices[i].Source = Al.GenSource();
            Voices[i].Source.SourceRelative = true;
        }

        _music = Al.GenSource();
        _music.SourceRelative = true;
        for (var i = 0; i < StreamBuffers; i++)
            MusicBuffers[i] = Al.GenBuffer();

        StartStream();
        Available = true;
        Log.Info($"Audio: {_device.Specifier}");
        return true;
    }

    /// Registers a generated sound under a name.
    public static void Add(string name, Sound sound)
    {
        if (!Available)
            return;
        var buffer = Al.GenBuffer();
        buffer.SetData(sound.Channels == 2 ? AlFormat.Stereo16 : AlFormat.Mono16, MemoryMarshal.AsBytes(sound.Samples.AsSpan()), sound.SampleRate);
        Sounds[name] = buffer;
    }

    private static float CategoryGain(AudioCategory category)
    {
        var s = Settings.Settings.Current;
        return category switch
        {
            AudioCategory.Effects => s.EffectsVolume,
            AudioCategory.Voice => s.VoiceVolume,
            AudioCategory.Interface => s.EffectsVolume * 0.8f,
            _ => s.MusicVolume,
        };
    }

    /// Plays a sound once: on a free voice, or the one used longest ago.
    public static void Play(string name, AudioCategory category = AudioCategory.Effects, float volume = 1f, float pitch = 1f)
    {
        if (!Available || !Sounds.TryGetValue(name, out var buffer))
            return;

        var index = -1;
        for (var k = 0; k < VoiceCount && index < 0; k++)
            if (Voices[(_next + k) % VoiceCount].Source.State != AlSourceState.Playing)
                index = (_next + k) % VoiceCount;
        if (index < 0)
            index = _next;
        _next = (index + 1) % VoiceCount;

        ref var voice = ref Voices[index];
        voice.Source.Stop();
        voice.Source.Buffer = buffer;
        voice.Source.Pitch = pitch;
        (voice.Category, voice.Volume) = (category, volume);
        voice.Source.Gain = volume * CategoryGain(category);
        voice.Source.Play();
    }

    /// Fades to a track (None for silence). Asking for the one already playing carries on with it.
    public static void PlayMusic(MusicTrack track)
    {
        lock (Gate)
            MusicPlayer.Play(track);
    }

    private static void StartStream()
    {
        foreach (var buffer in MusicBuffers)
            FillMusic(buffer);

        _music.Looping = false;
        _music.QueueBuffers(MusicBuffers);
        _music.Play();
        _feeding = true;
        _feeder = new Thread(Feed) { IsBackground = true, Name = "Music" };
        _feeder.Start();
    }

    /// The music kept fed: each block played refilled and queued again, its volume as the settings have it.
    private static void Feed()
    {
        Span<AlBuffer> one = stackalloc AlBuffer[1];
        while (_feeding)
        {
            lock (Gate)
            {
                _music.Gain = Settings.Settings.Current.MusicVolume;
                var processed = _music.BuffersProcessed;
                while (processed-- > 0)
                {
                    _music.UnqueueBuffers(one);
                    FillMusic(one[0]);
                    _music.QueueBuffers(one);
                }

                // (Starved: start again.)
                if (_music.State != AlSourceState.Playing)
                    _music.Play();
            }

            Thread.Sleep(10);
        }
    }

    private static void FillMusic(AlBuffer buffer)
    {
        // A block can come back empty where one file ends and the next opens; try again, then fall back to silence.
        var frames = 0;
        for (var tries = 0; frames == 0 && tries < 4; tries++)
            frames = MusicPlayer.Render(MusicScratch);

        if (frames == 0)
        {
            frames = StreamFrames;
            Array.Clear(MusicScratch);
        }

        buffer.SetData(AlFormat.Stereo16, MemoryMarshal.AsBytes(MusicScratch.AsSpan(0, frames * 2)), MusicPlayer.SampleRate);
    }

    /// Every frame: the volume settings put on the sounds playing.
    public static void Update()
    {
        if (!Available)
            return;

        var settings = Settings.Settings.Current;
        Al.Listener.Gain = settings.MasterVolume;
        for (var i = 0; i < VoiceCount; i++)
            if (Voices[i].Source.State == AlSourceState.Playing)
                Voices[i].Source.Gain = Voices[i].Volume * CategoryGain(Voices[i].Category);
    }

    public static void Shutdown()
    {
        if (!Available)
            return;

        _feeding = false;
        _feeder?.Join();
        foreach (var voice in Voices)
            voice.Source.Stop();
        _music.Stop();
        Al.DeleteSources([_music]);
        Al.DeleteSources(Voices.Select(v => v.Source).ToArray());
        Al.DeleteBuffers(MusicBuffers);
        Al.DeleteBuffers(Sounds.Values.ToArray());
        Sounds.Clear();
        MusicPlayer.Dispose();
        Context.MakeCurrent(null);
        _context?.Dispose();
        _device?.Dispose();
        Available = false;
    }
}
