using System.Buffers.Binary;

namespace RailWerkz.Core.Audio;

/// PCM sound data in memory: 16-bit, mono or stereo.
public sealed class Sound(short[] samples, int channels, int sampleRate)
{
    public short[] Samples { get; } = samples;
    public int Channels { get; } = channels;
    public int SampleRate { get; } = sampleRate;
}
