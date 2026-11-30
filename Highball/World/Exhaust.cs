namespace Highball.World;

/// A locomotive's stack this frame (VehicleMeshes.Stacks): which it is (the same from frame to frame), its mouth (the route's metres),
/// which way along and across the engine it lies, and its diesel.
public readonly record struct ExhaustStack(long Key, (double X, double Y, double Z) Mouth, float3 Along, float3 Across, VehicleEngine Engine);

/// One piece of a plume as it's marched (Smoke): a capsule from one puff to the next (the route's metres), its radius at each end; how
/// thick its smoke is at its heart (per metre), how sooty (0 a grey haze, 1 black), how old (seconds), how round (0 frayed into wisps,
/// 1 the billows of turbo lag), and how hot the air in it still is (0 to 1: how far it bends the light through it).
public readonly record struct SmokeSegment(double AX, double AY, double AZ, float RadiusA, double BX, double BY, double BZ, float RadiusB,
    float Density, float Soot, float Age, float Billow, float Heat);

/// The exhaust from every locomotive's stack: a stream of puffs, each carrying its share of the smoke and of the stack's heat, rising,
/// spreading and drifting, joined into capsules for marching (Smoke). A diesel smokes black when there's more fuel going in than air to
/// burn it, and otherwise runs nearly clean:
///  - opening the throttle, the fuel's there at once but the turbo takes seconds to spool up and bring the air, and till it does it
///    pours black, round billows (the GE's turbo lag), the further and faster it's opened from low revs the more;
///  - loaded hard at a crawl, before the boost's built, it smokes a lighter grey-black;
///  - running steady, even in notch 8, there's only a thin haze, and the shimmer of hot air over the stack, more as it's revved.
/// The air round each engine isn't still: gusts that wander, different for each, so no two plumes or moments are quite alike.
public sealed class Exhaust
{
    /// The most puffs at once, all engines together: the oldest go first beyond it.
    public const int MaxPuffs = 4000;

    /// A stack's mouth, metres across and along the engine (the AC4400CW's).
    private static readonly float2 Opening = new(0.55f, 1.2f);

    /// Faster than this between frames (metres a second), a stack's jumped, not moved.
    private const float MostSpeed = 80f;

    /// How long a puff's heat takes to fade (seconds, to about a third) in still air, and how fast the air past a stack has to go (metres
    /// a second) to mix it away twice as fast; and how fast to halve how long its smoke lasts. Under way the air tears the exhaust apart
    /// and mixes it in, so its heat and smoke don't trail far behind.
    private const float HeatFade = 0.9f, HeatMixing = 5f, SmokeMixing = 18f;

    private struct Puff
    {
        public double X, Y, Z;
        public float3 Velocity, Drift;
        public float Radius0, Growth, Density0, Heat0, HeatLife, Soot, Age, Life, Lift, Billow;
        public long Chain;
        public float Radius, Density, Heat;
    }

    private sealed class Emitter
    {
        public float Owed;      // puffs due but not yet put out
        public float Boost;     // the turbo's air, as a share of what full fuel needs, lagging the fuel
        public float Heat;      // the stack's heat, 0 to 1, coming up as it's revved and dying away slowly
        public float Clock;
        public float Phase;     // where this engine's gusts are, so engines differ
        public (double X, double Y, double Z) Mouth;
        public float3 Velocity; // the stack's own, from where it was
        public bool Seen;
    }

    private readonly List<Puff> _puffs = [];
    private readonly List<SmokeSegment> _segments = [];
    private readonly Dictionary<long, int> _last = [];
    private readonly Dictionary<long, Emitter> _emitters = [];
    private readonly Random _random = new(7);

    /// The plumes as they're to be marched this frame.
    public IReadOnlyList<SmokeSegment> Segments => _segments;

    /// A frame: each stack given puts out what it's due, those not given since stop, every puff moves on by dt, the spent ones go, and
    /// what's left's joined into capsules.
    public void Update(IEnumerable<ExhaustStack> stacks, float dt)
    {
        if (dt <= 0f)
            return;
        foreach (var e in _emitters.Values)
            e.Seen = false;
        foreach (var stack in stacks)
            Emit(stack, dt);
        foreach (var (key, e) in _emitters)
            if (!e.Seen)
                _emitters.Remove(key);
        Move(dt);
        Join();
    }

    private void Emit(ExhaustStack stack, float dt)
    {
        if (!_emitters.TryGetValue(stack.Key, out var e))
            _emitters[stack.Key] = e = new Emitter { Phase = (float)_random.NextDouble() * 100f, Heat = 0.6f, Mouth = stack.Mouth };
        e.Seen = true;
        e.Clock += dt;

        // (The stack's own motion, from where it was, settled a little so a snapshot's step doesn't jolt it; a jump (the train put down
        // somewhere else) isn't motion.)
        var moved = new float3((float)(stack.Mouth.X - e.Mouth.X), (float)(stack.Mouth.Y - e.Mouth.Y), (float)(stack.Mouth.Z - e.Mouth.Z)) * (1f / dt);
        if (Length(moved) > MostSpeed)
            moved = e.Velocity;
        e.Velocity += (moved - e.Velocity) * MathF.Min(1f, dt / 0.15f);
        e.Mouth = stack.Mouth;
        var speed = Length(e.Velocity);
        var revs = Math.Clamp(stack.Engine.Revs, 0f, 1f);
        var load = Math.Clamp(stack.Engine.Load, 0f, 1f);

        var t = e.Clock + e.Phase;
        var gust = new float3(MathF.Sin(t * 0.37f) * 0.9f + MathF.Sin(t * 1.31f + 1.7f) * 0.45f, MathF.Sin(t * 0.83f + 0.4f) * 0.25f,
            MathF.Cos(t * 0.29f + 2.1f) * 0.9f + MathF.Sin(t * 1.07f + 0.9f) * 0.45f);

        // The heat: up over a few seconds as it's revved, down slowly.
        var heat = 0.5f + 0.5f * revs;
        e.Heat += (heat - e.Heat) * MathF.Min(1f, dt / (heat > e.Heat ? 3f : 25f));

        // The fuel the governor's giving and the air the turbo's bringing for it: the boost comes up behind the fuel over a few seconds,
        // and falls away faster. While the fuel's ahead of the air it smokes. Loaded hard at a crawl the boost never builds and it pours.
        var fuel = revs * (0.35f + 0.65f * load);
        e.Boost += (fuel - e.Boost) * MathF.Min(1f, dt / (fuel > e.Boost ? 2.8f : 0.7f));
        var rich = Math.Clamp((fuel - e.Boost) * 3.5f, 0f, 1f);
        var lugging = load * load * Math.Clamp(1f - speed / 10f, 0f, 1f) * 0.8f;
        var black = MathF.Max(rich, lugging);

        var clean = 0.04f + 0.1f * revs * load;
        var plume = (clean + 16f * MathF.Pow(black, 1.1f)) / (1f + speed / 14f);
        var soot = Math.Clamp(0.35f + 0.65f * black / MathF.Max(black + clean, 1e-3f), 0f, 1f);
        var billow = 0.6f * rich;
        var exit = 1.5f + 3f * revs + 4f * black;
        var lift = 0.6f + 1.2f * black + 0.8f * e.Heat;
        var life = (1.8f + 2.8f * black) / (1f + speed / SmokeMixing);
        var heatLife = HeatFade / (1f + speed / HeatMixing);
        var growth = 0.6f + 0.9f * black + 0.03f * speed + 0.4f * billow;

        // Enough of them that each is well inside the one before as it leaves: the faster it goes (out of the stack, or past in the
        // air under way), the more.
        var rate = Math.Clamp(MathF.Max(exit, speed) * 2f, 8f, 25f);
        var half = Opening * 0.5f;
        var r0 = MathF.Max(0.28f, 0.45f * MathF.Max(half.X, half.Y)) * (1f + 0.8f * billow + 0.4f * black);
        var up = new float3(0f, 1f, 0f);
        e.Owed += rate * dt;
        while (e.Owed >= 1f)
        {
            e.Owed -= 1f;
            // (Somewhere over the mouth, a little way up it by the end of this frame, so they're evenly spaced.)
            var lag = (float)_random.NextDouble() * dt;
            var a = ((float)_random.NextDouble() * 2f - 1f) * half.X * 0.6f;
            var b = ((float)_random.NextDouble() * 2f - 1f) * half.Y * 0.6f;
            var start = stack.Across * a + stack.Along * b + up * (exit * lag + 0.05f);
            var jitter = new float3((float)_random.NextDouble() - 0.5f, (float)_random.NextDouble() - 0.5f, (float)_random.NextDouble() - 0.5f) * 0.7f;
            if (_puffs.Count >= MaxPuffs)
                _puffs.RemoveAt(0);
            _puffs.Add(new Puff
            {
                X = stack.Mouth.X + start.X, Y = stack.Mouth.Y + start.Y, Z = stack.Mouth.Z + start.Z,
                Velocity = e.Velocity + up * exit + jitter,
                Drift = gust,
                Radius0 = r0 * (0.8f + 0.4f * (float)_random.NextDouble()),
                Growth = growth * (0.8f + 0.4f * (float)_random.NextDouble()),
                Density0 = plume * (0.7f + 0.6f * (float)_random.NextDouble()),
                Heat0 = e.Heat,
                HeatLife = heatLife,
                Soot = soot,
                Age = lag,
                Life = life * (0.75f + 0.5f * (float)_random.NextDouble()),
                Lift = lift,
                Billow = billow,
                Chain = stack.Key,
            });
        }
    }

    /// Every puff on by dt: the air takes it (a small one slowed to it quickly, a big one more slowly, harder the faster it's going
    /// through it, so under way the plume's laid back flat), it rises while it's hot and drifts with the gusts; it grows, its smoke
    /// spreading thinner, in over its first moments and out over its last; its heat gone in about a second standing, sooner under way.
    private void Move(float dt)
    {
        for (var i = _puffs.Count - 1; i >= 0; i--)
        {
            var p = _puffs[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                _puffs.RemoveAt(i);
                continue;
            }

            var radius = p.Radius0 + p.Growth * MathF.Pow(p.Age, 0.75f);
            var still = p.Drift + new float3(0f, p.Lift * MathF.Exp(-p.Age / 3f) + 0.1f, 0f);
            var through = still - p.Velocity;
            var drag = 1.8f / (1f + radius * 0.6f) * (1f + Length(through) / 5f);
            p.Velocity += through * MathF.Min(1f, drag * dt);
            p.X += p.Velocity.X * dt;
            p.Y += p.Velocity.Y * dt;
            p.Z += p.Velocity.Z * dt;

            var thin = p.Radius0 / radius;
            var fade = Math.Clamp(p.Age / 0.1f, 0f, 1f) * (1f - Smooth(p.Life * 0.3f, p.Life, p.Age));
            p.Radius = radius;
            p.Density = p.Density0 * thin * thin * fade;
            p.Heat = p.Heat0 * Math.Clamp(p.Age / 0.05f, 0f, 1f) * MathF.Exp(-p.Age / p.HeatLife);
            _puffs[i] = p;
        }
    }

    /// Each engine's puffs joined in the order they left its stack into capsules; one too far from the one before (the plume's broken)
    /// stands as a ball on its own; those with neither smoke nor heat left to show, left out.
    private void Join()
    {
        _segments.Clear();
        _last.Clear();
        static bool Shows(in Puff p) => p.Density > 0.002f || p.Heat > 0.01f;
        for (var i = 0; i < _puffs.Count; i++)
        {
            var p = _puffs[i];
            var joined = false;
            if (_last.TryGetValue(p.Chain, out var j))
            {
                var q = _puffs[j];
                var (dx, dy, dz) = (p.X - q.X, p.Y - q.Y, p.Z - q.Z);
                var reach = 2.5 * (p.Radius + q.Radius);
                if (dx * dx + dy * dy + dz * dz < reach * reach && (Shows(p) || Shows(q)))
                {
                    _segments.Add(new SmokeSegment(q.X, q.Y, q.Z, q.Radius, p.X, p.Y, p.Z, p.Radius, 0.5f * (p.Density + q.Density), 0.5f * (p.Soot + q.Soot),
                        0.5f * (p.Age + q.Age), 0.5f * (p.Billow + q.Billow), 0.5f * (p.Heat + q.Heat)));
                    joined = true;
                }
            }

            if (!joined && Shows(p))
                _segments.Add(new SmokeSegment(p.X, p.Y, p.Z, p.Radius, p.X, p.Y, p.Z, p.Radius, p.Density, p.Soot, p.Age, p.Billow, p.Heat));
            _last[p.Chain] = i;
        }
    }

    private static float Length(float3 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static float Smooth(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
