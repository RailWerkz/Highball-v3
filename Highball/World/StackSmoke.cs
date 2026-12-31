using Brutal.Numerics;

namespace Highball.World;

/// What a building's stack gives off (its node's name in the model: smoke_<kind>_1): white steam, black smoke, or a thin grey haze.
public enum StackKind { Steam, Black, Haze }

/// A building's stack, where it is now: its own number (the same each frame), what it gives off, its mouth's middle (the route's metres) and
/// how wide the mouth is (its radius).
public readonly record struct Chimney(long Key, StackKind Kind, double X, double Y, double Z, float Radius);

/// The smoke from the buildings' stacks (BuildingMeshes.Chimneys): from each a stream of puffs, rising and spreading fast near the mouth and
/// slower as it cools, bent over and carried off by the wind, thinning till it's gone; marched with the engines' (Smoke), its billows bigger.
/// None with the Industry smoke setting off.
public sealed class StackSmoke
{
    /// The most puffs there are at once, all the stacks' together: past it, the last stacks go without.
    public const int MaxPuffs = 1200;

    private const float Every = 0.9f;

    /// How each kind looks: how thick it is at the mouth (per metre), how sooty (as SmokeSegment's), how fast it thins as it spreads (the power of
    /// how much wider it's got), how long it lasts (seconds), and how round its billows are.
    private readonly record struct Look(float Density, float Soot, float Thins, float Life, float Billow);

    private static Look Of(StackKind kind) => kind switch
    {
        StackKind.Steam => new Look(1.2f, -1f, 1.3f, 68f, 1f),
        StackKind.Black => new Look(1f, 1f, 1.35f, 62f, 0.75f),
        _ => new Look(0.07f, 0.1f, 1.3f, 45f, 0.4f),
    };

    private struct Puff
    {
        public double X, Z;
        public float Up, Age, SideX, SideZ;
    }

    private sealed class Stream
    {
        /// (Oldest first.)
        public readonly List<Puff> Puffs = [];
        public Chimney From;
        public float Next;
        public uint Made;
        public bool Seen;
    }

    private readonly Dictionary<long, Stream> _streams = [];
    private readonly List<long> _gone = [];
    private readonly List<SmokeSegment> _segments = [];

    public IReadOnlyList<SmokeSegment> Segments => _segments;

    /// How far the wind's carried the smoke all told (metres), so its billows go with it.
    public (double X, double Y, double Z) Drift { get; private set; }

    /// A frame's: every stack there is now, the wind (m/s, the route's x and z), and how long since the last (seconds). A stack not seen before
    /// has been going a while already.
    public void Update(IEnumerable<Chimney> stacks, (double X, double Z) wind, float dt)
    {
        dt = Math.Clamp(dt, 0f, 0.25f);
        foreach (var stream in _streams.Values)
            stream.Seen = false;
        var room = MaxPuffs;
        foreach (var stack in stacks)
        {
            room -= (int)(Of(stack.Kind).Life / Every) + 2;
            if (room < 0)
                break;
            // (Moved or changed: begun again where it is now.)
            if (!_streams.TryGetValue(stack.Key, out var stream) || stream.From != stack)
            {
                _streams[stack.Key] = stream = new Stream { From = stack };
                for (var t = 0f; t < Of(stack.Kind).Life; t += Every * 0.5f)
                    Step(stream, wind, Every * 0.5f);
            }

            stream.Seen = true;
            Step(stream, wind, dt);
        }

        _gone.Clear();
        foreach (var (key, stream) in _streams)
            if (!stream.Seen)
                _gone.Add(key);
        foreach (var key in _gone)
            _streams.Remove(key);
        Drift = (Drift.X + wind.X * dt, Drift.Y + 1.2 * dt, Drift.Z + wind.Z * dt);
        _segments.Clear();
        foreach (var stream in _streams.Values)
            Join(stream);
    }

    private static void Step(Stream stream, (double X, double Z) wind, float dt)
    {
        var puffs = stream.Puffs;
        var life = Of(stream.From.Kind).Life;
        var speed = (float)Math.Sqrt(wind.X * wind.X + wind.Z * wind.Z);
        for (var i = 0; i < puffs.Count; i++)
        {
            var p = puffs[i];
            // (Out of the mouth straight up, taken up by the wind over the first seconds.)
            var taken = 1f - MathF.Exp(-(p.Age + dt * 0.5f) / 2.2f);
            var stray = MathF.Min(p.Age / 12f, 1f);
            p.X += (wind.X * taken + p.SideX * stray) * dt;
            p.Z += (wind.Z * taken + p.SideZ * stray) * dt;
            // (The rise of a hot plume: with the two thirds power of how long it's been going, less in more wind; and its push out of the stack.)
            p.Up += (4.9f / MathF.Cbrt(p.Age + 1.5f) / MathF.Cbrt(MathF.Max(speed, 1f)) + 7f * MathF.Exp(-p.Age / 1.1f)) * dt;
            p.Age += dt;
            puffs[i] = p;
        }

        while (puffs.Count > 0 && puffs[0].Age > life)
            puffs.RemoveAt(0);
        for (stream.Next -= dt; stream.Next <= 0f; stream.Next += Every)
        {
            var n = stream.Made++;
            puffs.Add(new Puff { X = stream.From.X, Z = stream.From.Z, SideX = 1.1f * Chance(n, stream.From.Key), SideZ = 1.1f * Chance(n + 7919, stream.From.Key) });
        }
    }

    /// A number from -1 to 1 for a puff of a stack's.
    private static float Chance(uint n, long key)
    {
        var h = (n * 2654435761u) ^ (uint)key * 40503u;
        h = (h ^ h >> 15) * 2246822519u;
        return ((h ^ h >> 13) & 0xffff) / 32767.5f - 1f;
    }

    private void Join(Stream stream)
    {
        var (from, look) = (stream.From, Of(stream.From.Kind));
        for (var i = stream.Puffs.Count - 1; i >= 0; i--)
        {
            // (Each puff on to the one that left after it, the newest on to the mouth.)
            var p = stream.Puffs[i];
            var next = i + 1 < stream.Puffs.Count ? stream.Puffs[i + 1] : new Puff { X = from.X, Z = from.Z };
            var (r, q) = (Radius(p, from), Radius(next, from));
            var spread = from.Radius / (0.5f * (r + q));
            // (Its age as a share of how long it lasts: smoke_march.comp breaks it up toward its end.)
            var gone = p.Age / look.Life;
            _segments.Add(new SmokeSegment(next.X, from.Y + next.Up, next.Z, q, p.X, from.Y + p.Up, p.Z, r, look.Density * MathF.Pow(spread, look.Thins) * (1f - gone) * (1f - gone * gone),
                look.Soot, gone, look.Billow, 0f));
        }
    }

    private static float Radius(in Puff p, in Chimney from) => from.Radius + 0.3f * p.Up + 0.07f * p.Age;
}
