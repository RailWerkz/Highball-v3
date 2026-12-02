namespace RailWerkz.Core.Audio;

/// PCM sound data in memory: 16-bit, mono or stereo.
public sealed class Sound(short[] samples, int channels, int sampleRate)
{
    public short[] Samples { get; } = samples;
    public int Channels { get; } = channels;
    public int SampleRate { get; } = sampleRate;

    /// A sound read whole from an Ogg Vorbis file (mono or stereo).
    public static Sound FromOgg(string file)
    {
        using var reader = new NVorbis.VorbisReader(file);
        var channels = Math.Min(reader.Channels, 2);
        var samples = new List<short>();
        var block = new float[4096 * reader.Channels];
        int read;
        while ((read = reader.ReadSamples(block, 0, block.Length)) > 0)
            for (var i = 0; i < read; i += reader.Channels)
                for (var c = 0; c < channels; c++)
                    samples.Add((short)(Math.Clamp(block[i + c], -1f, 1f) * 32767f));
        return new Sound([.. samples], channels, reader.SampleRate);
    }
}
