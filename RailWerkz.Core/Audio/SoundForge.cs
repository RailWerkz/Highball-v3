using RailWerkz.Core.Utils;

namespace RailWerkz.Core.Audio;

/// Sounds the content doesn't have, built from noise at startup: the typewriter's key.
public static class SoundForge
{
    private const int Rate = 44100;

    private static float Env(float t, float attack, float decay) => t < attack ? t / attack : MathF.Exp(-(t - attack) / decay);

    /// One key of the typewriter.
    public static Sound Tick()
    {
        var rng = new Rng(77);
        var count = (int)(0.02f * Rate);
        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)Rate;
            samples[i] = (short)(Math.Clamp(MathF.Tanh((rng.Next() * 2f - 1f) * 0.28f * Env(t, 0.0005f, 0.004f)), -1f, 1f) * 32767f);
        }

        return new Sound(samples, 1, Rate);
    }
}
