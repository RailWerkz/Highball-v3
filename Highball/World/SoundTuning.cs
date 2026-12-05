using System.Text.Json;
using RailWerkz.Core.Audio;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The locomotives' sounds as they're tuned by ear (the Sounds window, F7), on top of what the FMOD project makes of them (Run8's own levels,
/// distances and cab: Tools/Audio/run8_match.py): each engine sound set's levels, the world's sounds as a whole, how much distance dulls
/// them, and how the code drives them. Read from Content/Audio/Tuning.json (none: as they're made), applied live, saved there as they're
/// let go of, so what's set is what everyone hears.
public sealed class SoundTuning
{
    /// One engine sound set's levels (dB, 0 as the project makes it): its engine, its start, its dynamic brake's blowers, its radiator
    /// fans, its compressor, its traction motors; and how much louder (or quieter) its engine is at full load than as made.
    public sealed class Levels
    {
        public float Engine { get; set; }
        public float Start { get; set; }
        public float Blower { get; set; }
        public float Fan { get; set; }
        public float Compressor { get; set; }
        public float Motors { get; set; }
        public float Load { get; set; }
        public float Horn { get; set; }
        public float Bell { get; set; }
    }

    /// Each set's, by its name (Vehicle.xml's Sounds Engine).
    public Dictionary<string, Levels> Sets { get; set; } = [];

    /// The world's sounds as a whole (dB).
    public float World { get; set; }

    /// How much distance dulls the highs (1 as made: full out to 40 m, dull a few hundred off; 2 twice as fast; 0 none).
    public float Air { get; set; } = 1f;

    /// The blowers' spin up and down (a share of their most a second), a GE's floor while in dynamic (from Floor to Floor + FloorSpread,
    /// each unit its own), how far each unit's pitch is off others of its kind (a share either way), and how much of a real Doppler shift's heard.
    public float BlowerUp { get; set; } = 0.5f;
    public float BlowerDown { get; set; } = 0.15f;
    public float Floor { get; set; } = 0.03f;
    public float FloorSpread { get; set; } = 0.05f;
    public float PitchSpread { get; set; } = 0.012f;
    public float Doppler { get; set; } = AudioEngine.DopplerScale;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static SoundTuning? _current;

    /// Where it's kept: the repository's Content when running from a checkout (so it's saved where a build won't overwrite it), else the
    /// game's own.
    private static string File => Path.Combine(ContentPath.SourceRoot, "Audio", "Tuning.json");

    /// The tuning in use (read once, the first time it's wanted, and applied).
    public static SoundTuning Current
    {
        get
        {
            if (_current is not null)
                return _current;
            try
            {
                _current = System.IO.File.Exists(File) ? JsonSerializer.Deserialize<SoundTuning>(System.IO.File.ReadAllText(File), Options) : null;
            }
            catch (Exception e)
            {
                Log.Warn($"Sound tuning: {e.Message}");
            }

            _current ??= new SoundTuning();
            _current.Apply();
            return _current;
        }
    }

    /// A set's levels (made, at nought, the first time it's asked for).
    public Levels For(string set)
    {
        if (!Sets.TryGetValue(set, out var levels))
            Sets[set] = levels = new Levels();
        return levels;
    }

    /// What's the audio engine's own put on it: the world's level and the Doppler shift.
    public void Apply()
    {
        AudioEngine.WorldGain = Gain(World);
        AudioEngine.Doppler = Doppler;
    }

    /// Written out.
    public void Save()
    {
        try
        {
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e)
        {
            Log.Warn($"Sound tuning not saved: {e.Message}");
        }
    }

    /// A level in dB as a volume (1 at nought).
    public static float Gain(float db) => MathF.Pow(10f, db / 20f);

    /// How far distance has dulled a sound (Dull, 0 to 1, as the FMOD project's events take it: placed's curve) at so far off (metres).
    public float Dull(double distance)
    {
        var cutoff = Lookup(Cutoffs, distance * Air);
        // (The cutoff found in the events' curve: Dull against cutoff, falling.)
        for (var k = 1; k < DullCurve.Length; k++)
            if (cutoff >= DullCurve[k].Cutoff)
            {
                var (a, b) = (DullCurve[k - 1], DullCurve[k]);
                return (float)(a.Dull + (b.Dull - a.Dull) * (a.Cutoff - cutoff) / (a.Cutoff - b.Cutoff));
            }

        return 1f;
    }

    /// A sound's cutoff by how far off it is (metres, Air's scaling taken in): as Run8's lose their highs.
    private static readonly (double X, double Y)[] Cutoffs = [(0, 22000), (40, 22000), (150, 6000), (300, 2500), (800, 1200), (1500, 900)];

    /// The events' Dull to their cutoff (the FMOD project's placed curve: keep the two the same).
    private static readonly (double Dull, double Cutoff)[] DullCurve = [(0, 22000), (0.25, 8000), (0.5, 3000), (0.75, 1200), (1, 500)];

    private static double Lookup((double X, double Y)[] curve, double x)
    {
        if (x <= curve[0].X)
            return curve[0].Y;
        for (var k = 1; k < curve.Length; k++)
            if (x <= curve[k].X)
                return curve[k - 1].Y + (curve[k].Y - curve[k - 1].Y) * (x - curve[k - 1].X) / (curve[k].X - curve[k - 1].X);
        return curve[^1].Y;
    }
}
