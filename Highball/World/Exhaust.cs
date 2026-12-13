namespace Highball.World;

/// A locomotive's stack this frame (VehicleMeshes.Stacks): which it is (the same from frame to frame), its mouth (the route's metres),
/// which way along and across the engine it lies, and its diesel.
public readonly record struct ExhaustStack(long Key, (double X, double Y, double Z) Mouth, float3 Along, float3 Across, VehicleEngine Engine);

/// A vehicle's leading end ploughing snow this frame (VehicleMeshes.Sprays): which it is, where its end is low over the rails (the route's
/// metres), which way it's going and across it, how fast (metres a second) and how deep the snow it's cutting is (metres); and its body,
/// for the bow wave round it: half its width, how high its roof is over At, and how long it is (metres).
public readonly record struct SnowSpray(long Key, (double X, double Y, double Z) At, float3 Along, float3 Across, float Speed, float Depth,
    float HalfWidth, float Roof, float Length);

/// A vehicle running through snow this frame (VehicleMeshes.Dusts), kicking up powder round its underside: which it is, the middle of its
/// underside over the rails (the route's metres), which way it's going and across it, how long it is (metres), how fast it's going (metres a
/// second) and how deep the snow lying is (metres).
public readonly record struct SnowDust(long Key, (double X, double Y, double Z) At, float3 Along, float3 Across, float Length, float Speed, float Depth);

/// A wrecked car's plume this frame (Wrecks): which it is, its model's origin (the route's metres, at the rails' level), which way along
/// it and up from it lie, how long it is (metres), and what's coming off it (each 0 to 1): fire, leaking vapour or fuel, dust, a blast.
public readonly record struct WreckPlume(long Key, (double X, double Y, double Z) At, float3 Along, float3 Up, float Length, float Fire, float Leak,
    float Dust, float Blast);

/// Inside the cab ridden in (VehicleMeshes.Inside): its box's middle relative to the camera, its turn and half its size (metres). What's
/// in the air outside is kept out of it: snow, motes and the plows' chunks (Particles), and the exhaust and thrown powder (Smoke).
public readonly record struct CabInside(float3 Centre, System.Numerics.Quaternion Turn, float3 Half)
{
    /// Packed for a shader (cab.glsl): the middle (w 1), the turn, half the size.
    public (float4, float4, float4) Packed => (new float4(Centre, 1f), new float4(Turn.X, Turn.Y, Turn.Z, Turn.W), new float4(Half, 0f));
}

/// A chunk of snow a plow's flung, as it's drawn (Particles): where its middle is (the route's metres), how big it is (metres, under one),
/// its own number (0 to 1023: its shape and how it tumbles, the same all its flight), and how much of it shows (0 to 1: it breaks up and
/// fades as it falls). From HeapSeeds on, instead a lump of the heap a plow pushes before it: still, broad and low.
public readonly record struct SnowChunk(double X, double Y, double Z, float Radius, int Seed, float Shows = 1f);

/// One piece of a plume as it's marched (Smoke): a capsule from one puff to the next (the route's metres), its radius at each end; how
/// thick its smoke is at its heart (per metre), how sooty (0 a grey haze, 1 black; below nought thrown snow, -1 white), how old (seconds), how round (0 frayed into wisps,
/// 1 the billows of turbo lag), how hot the air in it still is (0 to 1: how far it bends the light through it), and how much of its haze
/// is the faint blue of a diesel's clean exhaust worked hard (0 to 1).
public readonly record struct SmokeSegment(double AX, double AY, double AZ, float RadiusA, double BX, double BY, double BZ, float RadiusB,
    float Density, float Soot, float Age, float Billow, float Heat, float Blue = 0f);

/// The exhaust from every locomotive's stack: a stream of puffs, each carrying its share of the smoke and of the stack's heat, rising,
/// spreading and drifting, joined into capsules for marching (Smoke). A diesel smokes black when there's more fuel going in than air to
/// burn it, and otherwise runs nearly clean:
///  - opening the throttle, the fuel's there at once but the turbo takes seconds to spool up and bring the air, and till it does it
///    pours black, round billows (the GE's turbo lag), the further and faster it's opened from low revs the more;
///  - loaded hard at a crawl, before the boost's built, it smokes a lighter grey-black;
///  - running steady there's only a thin haze, and the shimmer of hot air over the stack, more as it's revved; worked hard (notch 8
///    under load) it blasts its hot gas out of the stack fast, a tall column of shimmer climbing high over it, and its haze turns a faint
///    blue.
/// The air round each engine isn't still: gusts that wander, different for each, so no two plumes or moments are quite alike.
public sealed class Exhaust
{
    /// The most puffs at once, all engines together: the oldest go first beyond it.
    public const int MaxPuffs = 4000;

    /// A stack's mouth, metres across and along the engine (the AC4400CW's).
    private static readonly float2 Opening = new(0.55f, 1.2f);

    /// Faster than this between frames (metres a second), a stack's jumped, not moved.
    private const float MostSpeed = 80f;


    private struct Puff
    {
        public double X, Y, Z;
        public float3 Velocity, Drift;
        public float Radius0, Growth, Density0, Heat0, HeatLife, Soot, Age, Life, Lift, Billow, Blue;
        public float RiseFade, Drag; // an engine's exhaust: how long its rise lasts (seconds) and how hard the air slows it (ExhaustTuning); others, 0
        public float Loose;     // how much less the air holds it back than smoke (0 to 1: a plow's powder, thrown hard, carries)
        public bool Dust;       // powder kicked up round a vehicle's underside (counted apart: MostDustPuffs)
        public double Ceiling;  // the most a plow's powder cloud rises to (its top, the route's metres): none, 0
        public long Bow;        // the plow whose bow wave carries it (its emitter's key, SnowSpray's this frame in _bows): none, 0
        public long Chain;
        public float Radius, Density, Heat;
    }

    private sealed class Emitter
    {
        public float Owed;      // puffs due but not yet put out
        public float ChunksOwed; // a plow's chunks due but not yet thrown
        public float Spindrift;  // a plow's specks of spindrift due but not yet thrown
        public float Boost;     // the turbo's air, as a share of what full fuel needs, lagging the fuel
        public float Heat;      // the stack's heat, 0 to 1, coming up as it's revved and dying away slowly
        public float Clock;
        public float Phase;     // where this engine's gusts are, so engines differ
        public (double X, double Y, double Z) Mouth;
        public float3 Velocity; // the stack's own, from where it was
        public bool Seen;
        public bool Burst;      // a wreck's blast already thrown out
        public int Spot;        // the next place along a wreck its plume comes from
    }

    /// The most chunks of thrown snow in the air at once, all plows together: the oldest go first beyond it.
    public const int MaxChunks = 2000;

    /// Where the numbers of the heaps' lumps start (SnowChunk): a thrown chunk's are below it.
    public const int HeapSeeds = 1024;

    /// How many lumps each plow's heap is, and how many of MaxChunks are kept for the heaps (the chunks in flight have the rest).
    private const int HeapLumps = 9, HeapRoom = 192;

    private readonly List<SnowChunk> _heaps = [];
    /// Each plow spraying this frame, by its emitter's key: its puffs' bow wave (Puff.Bow).
    private readonly Dictionary<long, SnowSpray> _bows = [];

    /// A chunk of snow in flight: where, how fast, how big, how old, how long it lasts, how low it falls before it's in the snow again, and
    /// the highest it's been.
    private struct Chunk
    {
        public double X, Y, Z;
        public float3 Velocity;
        public float Radius, Age, Life;
        public double Floor;
        public int Seed;
        public float Drag;     // how much the air holds it back (a chunk's 0.06, the fine spindrift's far more: it hangs and drifts)
        public double Top;
        public long Bow;       // the plow that threw it, whose bow wave it meets (its emitter's key, as Puff.Bow): none, 0
    }

    /// The most of the puffs the plows' powder may have at once, all together, so a long plow train can't crowd out the engines' exhaust.
    private const int MostSprayPuffs = MaxPuffs * 3 / 5;

    /// How wide a plow's front is (metres: a pilot plow's, the gauge and a bit), and how many puffs of powder, and chunks, each cubic
    /// metre of snow it moves makes (powder: hard frost's; chunks: near freezing's).
    private const float PlowWidth = 3.0f, PuffsPerCube = 2.6f, ChunksPerCube = 4.5f;

    /// The speed past which a plow throws its snow no harder (m/s: 45 mph): faster, as much is thrown, as high and as far, and only
    /// carried on further with the train.
    private const float MostThrown = 20.1f;

    /// How slowly the throw grows at low speed (the power of speed's share of MostThrown): what 4 mph threw before, it throws at 10.
    private const float ThrowCurve = 1.6f;

    /// The highest a plow's cloud stands over the rails (metres: 40 ft), however fast it's going: room for it to spread and thin as it
    /// drifts, its throw the same (at 25 ft its top met this and stopped flat).
    private const float SprayTop = 12.2f;

    private int _sprayPuffs;

    /// The most of the puffs the snow dust round the vehicles' undersides may have at once, all together (a long train near the camera
    /// can't crowd out the plows' powder or the exhaust), and how many it has.
    private const int MostDustPuffs = MaxPuffs / 4;
    private int _dustPuffs;

    /// Where the snow dust's chains start (apart from the stacks', sprays' and wrecks'), and how many places along a vehicle it comes
    /// from on each side (each its own chain).
    private const long DustKeys = 1L << 52;
    private const int DustSpots = 4;

    private readonly List<Chunk> _chunks = [];
    private readonly List<SnowChunk> _chunkViews = [];

    /// The chunks of thrown snow in the air this frame.
    public IReadOnlyList<SnowChunk> Chunks => _chunkViews;

    private readonly List<Puff> _puffs = [];
    private readonly List<SmokeSegment> _segments = [];
    private readonly Dictionary<long, int> _last = [];
    private readonly Dictionary<long, Emitter> _emitters = [];
    private readonly Random _random = new(7);

    /// The plumes as they're to be marched this frame.
    public IReadOnlyList<SmokeSegment> Segments => _segments;

    /// A frame: each stack given puts out what it's due, those not given since stop, every puff moves on by dt, the spent ones go, and
    /// what's left's joined into capsules.
    public void Update(IEnumerable<ExhaustStack> stacks, IEnumerable<SnowSpray> sprays, IEnumerable<SnowDust> dusts, IEnumerable<WreckPlume> plumes, float dt)
    {
        if (dt <= 0f)
            return;
        foreach (var e in _emitters.Values)
            e.Seen = false;
        _heaps.Clear();
        _bows.Clear();
        foreach (var stack in stacks)
            Emit(stack, dt);
        foreach (var spray in sprays)
            Spray(spray, dt);
        foreach (var dust in dusts)
            Dust(dust, dt);
        foreach (var plume in plumes)
            Plume(plume, dt);
        foreach (var (key, e) in _emitters)
            if (!e.Seen)
                _emitters.Remove(key);
        Move(dt);
        Fly(dt);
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

        var tune = ExhaustTuning.Current;
        // The heat: up over a few seconds as it's revved, down slowly.
        var heat = 0.5f + 0.5f * revs;
        e.Heat += (heat - e.Heat) * MathF.Min(1f, dt / (heat > e.Heat ? 3f : 25f));

        // The fuel the governor's giving and the air the turbo's bringing for it: the boost comes up behind the fuel over a few seconds,
        // and falls away faster. While the fuel's ahead of the air it smokes. Loaded hard at a crawl the boost never builds and it pours.
        var fuel = revs * (0.35f + 0.65f * load);
        e.Boost += (fuel - e.Boost) * MathF.Min(1f, dt / (fuel > e.Boost ? tune.TurboSpool : tune.TurboDrop));
        var rich = Math.Clamp((fuel - e.Boost) * tune.Rich, 0f, 1f);
        var lugging = load * load * Math.Clamp(1f - speed / 10f, 0f, 1f) * tune.Lugging;
        var black = MathF.Max(rich, lugging);

        // (Worked hard (push: its revs and its load together, 1 in notch 8 pulling its hardest): its turbo's at full boost and its gas
        // blasts out of the stack, fast and hot, and climbs: faster out, more rise, living longer, its heat lasting longer and its puffs
        // spreading as a jet does; and its clean haze a faint blue, the more the harder it's worked, none while it's smoking.)
        var push = revs * load;
        var clean = tune.Haze + tune.HazeWorked * push;
        var plume = (clean + tune.BlackThickness * MathF.Pow(black, 1.1f)) / (1f + speed / 14f);
        var soot = Math.Clamp(0.35f + 0.65f * black / MathF.Max(black + clean, 1e-3f), 0f, 1f);
        var billow = tune.Billow * rich;
        var blue = Math.Clamp(tune.Blue * push * push * (1f - black), 0f, 1f);
        var exit = tune.Exit + tune.ExitRevs * revs + tune.ExitBlack * black + tune.ExitWorked * push;
        var lift = tune.Lift + tune.LiftBlack * black + tune.LiftHeat * e.Heat + tune.LiftWorked * push;
        var life = (tune.Life + tune.LifeBlack * black + tune.LifeWorked * push) / (1f + speed / MathF.Max(tune.SmokeMixing, 0.1f));
        var heatLife = tune.HeatLife * (1f + tune.HeatWorked * push) / (1f + speed / MathF.Max(tune.HeatMixing, 0.1f));
        var growth = tune.Growth + tune.GrowthBlack * black + 0.03f * speed + 0.4f * billow + tune.GrowthWorked * push;

        // Enough of them that each is well inside the one before as it leaves: the faster it goes (out of the stack, or past in the
        // air under way), the more.
        var rate = Math.Clamp(MathF.Max(exit, speed) * 2f, 8f, MathF.Max(tune.MostPuffs, 8f));
        var half = Opening * 0.5f;
        var r0 = MathF.Max(0.28f, tune.Size * MathF.Max(half.X, half.Y)) * (1f + 0.8f * billow + 0.4f * black);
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
            _puffs.Add(new Puff
            {
                X = stack.Mouth.X + start.X, Y = stack.Mouth.Y + start.Y, Z = stack.Mouth.Z + start.Z,
                Velocity = e.Velocity + up * exit + jitter,
                Drift = gust,
                Radius0 = r0 * (0.8f + 0.4f * (float)_random.NextDouble()),
                Growth = growth * (0.8f + 0.4f * (float)_random.NextDouble()),
                Density0 = plume * (0.7f + 0.6f * (float)_random.NextDouble()),
                Heat0 = e.Heat * tune.Shimmer,
                HeatLife = heatLife,
                Soot = soot,
                Age = lag,
                Life = life * (0.75f + 0.5f * (float)_random.NextDouble()),
                Lift = lift,
                Billow = billow,
                Blue = blue,
                RiseFade = MathF.Max(tune.RiseFade, 0.1f),
                Drag = tune.Drag,
                Chain = stack.Key,
            });
        }
    }

    /// A plow's spray, as a wedge throws it: the snow it cuts (its front's width by the snow's depth, at its speed) leaves both blades out
    /// and up at about the train's own speed, more up the deeper, and deep and fast some goes straight up over it. Powder bursts into
    /// clouds that the air soon stops (a second or so), billowing out to several metres across as they take in air, wider than the
    /// engine, then hanging, drifting with the wind and settling slowly. Chunks fly on in long arcs out to the sides and fall back into
    /// the snow, puffing as they land: most small, a few big. Hard frost's powder is mostly cloud; wet snow near freezing breaks up more
    /// into chunks. The powder's drawn white (Soot -1) in the same plumes as the smoke (kept apart from it there); the chunks as Particles do.
    private void Spray(SnowSpray spray, float dt)
    {
        var key = -1 - spray.Key;
        if (!_emitters.TryGetValue(key, out var e))
            _emitters[key] = e = new Emitter { Phase = (float)_random.NextDouble() * 100f, Mouth = spray.At };
        e.Seen = true;
        _bows[key] = spray;
        var speed = spray.Speed;
        // (How hard the blades throw what they cut (0 to 1): growing with the train's speed, slowly at first, a little puff at a crawl and
        // a modest one by 10 mph, faster on, all of it by MostThrown, past which it goes no higher or further, only on with the train; and
        // as a speed.)
        var strength = MathF.Pow(MathF.Min(speed, MostThrown) / MostThrown, ThrowCurve);
        var hard = MostThrown * strength;
        var depth = Math.Clamp(spray.Depth, 0f, 2f);
        var weather = Sim.Weather.Now;
        var wet = Math.Clamp((weather.Temperature + 8f) / 8f, 0f, 1f);
        var moved = PlowWidth * depth * hard;
        // (How thick the powder is as it comes off: a thin little cloud at a walk, thickening with speed.)
        var thickness = 0.2f + 0.8f * strength;
        var up = new float3(0f, 1f, 0f);
        var (windX, windZ) = weather.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        float Random() => (float)_random.NextDouble();

        e.Owed += Math.Min(moved * PuffsPerCube * (1.2f - 0.5f * wet), 140f) * dt;
        // (How much of the powder comes up off the plow's nose rather than its blades: more the deeper and faster it's going; enough, as
        // it rises and spreads as the sides' does, to fill the middle between their two clouds rather than leave a gap over the track.)
        var bow = Math.Clamp(0.45f + 0.3f * depth + 0.008f * hard, 0f, 0.7f) * Math.Clamp(depth / 0.15f, 0f, 1f);
        var chunksOwed = moved * ChunksPerCube * (0.6f + 1.0f * wet) * Math.Clamp(depth / 0.2f, 0f, 1f) * dt;
        // (What the nose's and the blades' puffs share, each then varied by its own randoms: big and thick from the start, swelling
        // less than they start, so the cloud stays a full, rounded mass as it grows rather than thinning to wisps; long lived, so it
        // hangs as the engine runs on through it and streams back along the train.)
        var radius0 = (0.9f + 0.8f * depth) * (0.5f + 0.5f * strength);
        var growth = 0.4f + 0.8f * strength + 0.04f * hard;
        var density0 = (2.2f + 4.4f * depth) * (1.2f - 0.4f * wet) * thickness;
        var life = 3f + 3f * strength + 2f * depth + hard * 0.1f;
        // (Its cloud's top: SprayTop over the rails, the plow's end standing about 0.2 m over them.)
        var ceiling = spray.At.Y - 0.2 + SprayTop;
        while (e.Owed >= 1f)
        {
            e.Owed -= 1f;
            if (_sprayPuffs >= MostSprayPuffs)
                continue;
            _sprayPuffs++;
            var side = Random() < 0.5f ? -1f : 1f;
            if (Random() < bow)
            {
                // (Off the plow's nose: ahead at nearly the train's speed and up, the air stopping it within moments, so the engine runs
                // on into it and it streams up over the pilot, the nose and the cab and back along the hood, rising and swelling as the
                // sides' clouds do, out to meet them.)
                // (As much cloud as each side's, but thrown less: up gently and across the whole nose, so it fills the middle over the
                // track between the sides' clouds rather than leaving a line down it.)
                var at = spray.Across * (side * Random() * 2.0f) + spray.Along * (0.4f + Random() * 0.5f) + up * (Random() * depth * 0.5f);
                _puffs.Add(new Puff
                {
                    X = spray.At.X + at.X, Y = spray.At.Y + at.Y, Z = spray.At.Z + at.Z,
                    Velocity = spray.Along * (speed * (0.8f + 0.25f * Random())) + spray.Across * (side * hard * (0.05f + 0.15f * Random()))
                        // (Up fast enough to clear the nose and the cab before the engine runs into it, its ceiling stopping it.)
                        + up * (hard * (0.5f + 0.3f * depth) * (0.7f + 0.6f * Random())),
                    Drift = wind,
                    Loose = 0.5f,
                    Ceiling = ceiling,
                    Bow = key,
                    Radius0 = radius0 * 1.25f,
                    Growth = growth * (0.8f + 0.4f * Random()),
                    Density0 = density0 * (0.6f + 0.8f * Random()),
                    HeatLife = 1f,
                    Soot = -1f,
                    Age = Random() * dt,
                    Life = life * (0.7f + 0.6f * Random()),
                    Lift = -0.5f,
                    Billow = 1f,
                    Chain = key * 4 + 2,
                });
                continue;
            }

            var over = depth > 0.6f && hard > 8f && Random() < 0.2f ? 1f : 0f;
            // (Off the blade: out at under half the train's speed and as much up, more up the deeper, carried on ahead with the engine
            // a while, so it billows round the nose and up the cab's sides rather than flying off sideways; over the top, nearly straight up.)
            // (Each at its own angle, from flat along the snow to steeply up, so the cloud stands on the ground out to the side and
            // fans up from it: thrown harder, the whole fan grows, its foot staying down rather than the lot lifting off.)
            var angle = Random();
            var thrown = hard * (0.25f + 0.35f * (1f - angle)) * (0.8f + 0.4f * Random()) * (1f - over * 0.7f);
            var lift = hard * (0.03f + (0.4f + 0.2f * depth) * angle) * (0.8f + 0.4f * Random()) * (1f + over * 0.8f);
            var start = spray.Across * (side * (1.1f + Random() * 0.5f)) + spray.Along * (0.3f + Random() * 0.4f) + up * (Random() * depth * 0.6f);
            _puffs.Add(new Puff
            {
                X = spray.At.X + start.X, Y = spray.At.Y + start.Y, Z = spray.At.Z + start.Z,
                Velocity = spray.Along * (speed * 0.55f) + spray.Across * (side * thrown) + up * lift,
                Drift = wind,
                Loose = 0.7f,
                Ceiling = ceiling,
                Bow = key,
                // (Big from the start at speed, swelling to several metres: the rolling clouds off each side; small and slow to spread at
                // a crawl.)
                Radius0 = radius0,
                Growth = growth * (0.8f + 0.4f * Random()),
                Density0 = density0 * (0.6f + 0.8f * Random()),
                Heat0 = 0f,
                HeatLife = 1f,
                Soot = -1f,
                Age = Random() * dt,
                Life = life * (0.7f + 0.6f * Random()),
                // (Powder settles slowly: the air holds it up a long while.)
                Lift = -0.5f,
                Billow = 1f,
                Chain = key * 4 + (side > 0f ? 1 : 0),
            });
        }

        // (The heap it pushes before it: lumps across its front on the snow's top just ahead of it, as big as the snow's deep and as it's
        // going, each the same lump frame to frame.)
        var heap = Math.Min(0.3f + 0.6f * depth, 0.95f) * Math.Clamp(speed / 4f, 0.3f, 1f);
        var top = spray.At.Y - 1.0 + depth;
        for (var k = 0; k < HeapLumps && _heaps.Count < HeapRoom; k++)
        {
            var across = (k / (HeapLumps - 1f) - 0.5f) * 2.8f;
            var size = heap * (1f - 0.35f * MathF.Abs(across) / 1.3f);
            var at = spray.Across * across + spray.Along * (0.2f + size * 0.4f + (k % 2) * size * 0.5f);
            _heaps.Add(new SnowChunk(spray.At.X + at.X, top + size * 0.05, spray.At.Z + at.Z, size,
                HeapSeeds + (int)(((spray.Key * HeapLumps + k) % HeapSeeds + HeapSeeds) % HeapSeeds)));
        }

        e.ChunksOwed += chunksOwed;
        while (e.ChunksOwed >= 1f)
        {
            e.ChunksOwed -= 1f;
            var side = Random() < 0.5f ? -1f : 1f;
            var thrown = hard * (0.6f + 0.6f * Random());
            var lift = hard * (0.3f + 0.12f * depth) * (0.5f + 0.7f * Random());
            var start = spray.Across * (side * (1.1f + Random() * 0.5f)) + spray.Along * (0.3f + Random() * 0.4f) + up * (Random() * depth * 0.5f);
            // (Sizes as broken crust's: many small, fewer and fewer big, from 6 cm to over half a metre across; bigger in wet snow.)
            var size = Random();
            _chunks.Add(new Chunk
            {
                X = spray.At.X + start.X, Y = spray.At.Y + start.Y, Z = spray.At.Z + start.Z, Top = spray.At.Y + start.Y,
                Velocity = spray.Along * (speed * 0.45f) + spray.Across * (side * thrown) + up * lift,
                Radius = 0.03f + (0.22f + 0.1f * wet) * MathF.Pow(size, 1.8f),
                Life = 6f,
                Drag = 0.06f,
                // (Down in the snow beside the cut: the plow's end stands about a metre over the formation, the snow's top its depth.)
                Floor = spray.At.Y - 1.0 + depth,
                Seed = _random.Next(1024),
                Bow = key,
            });
        }

        // (Spindrift: fine glittering specks off the plow's nose, up round the pilot and the cab's front, that the air stops at once, so
        // they hang where they're thrown as the engine runs past them, drifting and settling.)
        e.Spindrift += moved * 8f * (1.2f - 0.6f * wet) * dt;
        while (e.Spindrift >= 1f)
        {
            e.Spindrift -= 1f;
            var start = spray.Across * ((Random() * 2f - 1f) * 1.8f) + spray.Along * (0.3f + Random() * 0.8f) + up * (Random() * (1.5f + depth * 2f));
            _chunks.Add(new Chunk
            {
                X = spray.At.X + start.X, Y = spray.At.Y + start.Y, Z = spray.At.Z + start.Z, Top = spray.At.Y + start.Y,
                Velocity = spray.Along * (speed * 0.9f) + up * (hard * (0.05f + 0.15f * Random())),
                Radius = 0.008f + 0.012f * Random(),
                Life = 1.5f + 2f * Random(),
                Drag = 0.25f,
                Floor = spray.At.Y - 1.0 + depth,
                Seed = _random.Next(1024),
                Bow = key,
            });
        }

        // (Past the most there may be in flight, the oldest go.)
        if (_chunks.Count > MaxChunks - HeapRoom)
            _chunks.RemoveRange(0, _chunks.Count - (MaxChunks - HeapRoom));
    }

    /// Snow dust round a vehicle's underside as it runs through snow: fine powder kicked up off the snow beside and under it by its
    /// trucks and the air it drags, low along its whole length, more the faster and deeper; thrown forward with it at most of its speed,
    /// the air soon holding it back so it hangs as a low haze round its wheels and drops behind, settling. Thin beside a plow's clouds.
    private void Dust(SnowDust dust, float dt)
    {
        var key = DustKeys + dust.Key * (DustSpots * 2);
        if (!_emitters.TryGetValue(key, out var e))
            _emitters[key] = e = new Emitter { Phase = (float)_random.NextDouble() * 100f, Mouth = dust.At };
        e.Seen = true;
        var strength = MathF.Pow(MathF.Min(dust.Speed, MostThrown) / MostThrown, ThrowCurve);
        var depth = Math.Clamp(dust.Depth, 0f, 1f);
        var wet = Math.Clamp((Sim.Weather.Now.Temperature + 8f) / 8f, 0f, 1f);
        var (windX, windZ) = Sim.Weather.Now.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        var up = new float3(0f, 1f, 0f);
        float Random() => (float)_random.NextDouble();

        e.Owed += MathF.Min(dust.Length * strength * Math.Clamp(depth / 0.3f, 0.2f, 1f) * 0.8f * (1.2f - 0.6f * wet), 14f) * dt;
        while (e.Owed >= 1f)
        {
            e.Owed -= 1f;
            if (_dustPuffs >= MostDustPuffs)
                continue;
            _dustPuffs++;
            var side = Random() < 0.5f ? -1f : 1f;
            var spot = (int)(Random() * DustSpots) % DustSpots;
            var along = ((spot + Random()) / DustSpots - 0.5f) * dust.Length;
            var start = dust.Along * along + dust.Across * (side * (0.6f + Random() * 0.9f)) + up * (Random() * 1.0f);
            _puffs.Add(new Puff
            {
                X = dust.At.X + start.X, Y = dust.At.Y + start.Y, Z = dust.At.Z + start.Z,
                // (Up the car's sides to its top at speed, hugging it rather than thrown off: a deep, full haze all along it.)
                Velocity = dust.Along * (dust.Speed * (0.6f + 0.3f * Random())) + dust.Across * (side * (0.4f + 1.0f * Random()) * strength) + up * (0.4f + 2.0f * Random() * strength),
                Drift = wind,
                Loose = 0.4f,
                Dust = true,
                // (Big and thick from the start, swelling less than they start, so it stays full as it grows; long lived, so it trails
                // back along the train as a sheet rather than puffs. Few and big rather than many and small: enough for every car near the
                // camera to stand in its haze within what may be drawn.)
                Radius0 = (0.9f + 0.5f * Random()) * (0.7f + 0.5f * strength),
                Growth = (0.4f + 0.9f * strength) * (0.8f + 0.4f * Random()),
                Density0 = (0.5f + 0.9f * depth) * (1.2f - 0.5f * wet) * (0.2f + 0.8f * strength) * (0.6f + 0.8f * Random()),
                HeatLife = 1f,
                Soot = -1f,
                Age = Random() * dt,
                Life = (2f + 2.5f * strength) * (0.7f + 0.6f * Random()),
                Lift = -0.4f,
                Billow = 1f,
                Chain = key + spot * 2 + (side > 0f ? 1 : 0),
            });
        }
    }

    /// Where wrecks' plumes' keys start (apart from the stacks' and sprays'), and how many places along a wreck its plume comes from
    /// (each its own chain of puffs, so they're not joined into streaks along it).
    private const long PlumeKeys = 1L << 50;
    private const int PlumeSpots = 4;
    private const float FireRate = 6f;

    /// A wrecked car's plume: a fire's thick black smoke pouring up hot from all along it and leaning off on the wind; leaking vapour or
    /// fuel, white and heavy, low over the ground; dust, grey-brown, settling; and a blast thrown out once as a great hot burst.
    private void Plume(WreckPlume plume, float dt)
    {
        var key = PlumeKeys + plume.Key * PlumeSpots;
        if (!_emitters.TryGetValue(key, out var e))
            _emitters[key] = e = new Emitter { Phase = (float)_random.NextDouble() * 100f, Mouth = plume.At };
        e.Seen = true;
        e.Mouth = plume.At;
        var (windX, windZ) = Sim.Weather.Now.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        float Random() => (float)_random.NextDouble();
        var length = MathF.Max(plume.Length, 4f);

        void Put(float3 from, float3 velocity, float radius, float growth, float density, float soot, float heat, float life, float lift, float billow,
            int spot)
        {
            _puffs.Add(new Puff
            {
                X = plume.At.X + from.X, Y = plume.At.Y + from.Y, Z = plume.At.Z + from.Z, Velocity = velocity, Drift = wind,
                Radius0 = radius * (0.8f + 0.4f * Random()), Growth = growth * (0.8f + 0.4f * Random()), Density0 = density * (0.7f + 0.6f * Random()),
                Heat0 = heat, HeatLife = 2.5f, Soot = soot, Age = Random() * dt, Life = life * (0.75f + 0.5f * Random()), Lift = lift, Billow = billow,
                Chain = key + spot,
            });
        }

        // (Somewhere along it, the places taken in turn; a little way up from its floor, or near its top.)
        (float3 From, int Spot) Along(float up)
        {
            var spot = e.Spot = (e.Spot + 1) % PlumeSpots;
            var z = ((spot + Random()) / PlumeSpots - 0.5f) * length * 0.9f;
            return (plume.Along * z + plume.Up * up, spot);
        }

        // (A fire's smoke as few big puffs, not many small: each one the smoke march steps through for every pixel it covers, and up
        // close a burning car fills the screen.)
        var rate = FireRate * plume.Fire + 10f * plume.Leak + 12f * plume.Dust;
        var up = new float3(0f, 1f, 0f);
        e.Owed += rate * dt;
        while (e.Owed >= 1f)
        {
            e.Owed -= 1f;
            var pick = Random() * rate;
            if (pick < FireRate * plume.Fire)
            {
                var (from, spot) = Along(2.5f);
                Put(from, up * (3f + 3f * plume.Fire), 1.2f, 1.9f, 10f * plume.Fire, 1f, plume.Fire, 9f, 3.5f, 0.7f, spot);
            }
            else if (pick < FireRate * plume.Fire + 10f * plume.Leak)
            {
                var (from, spot) = Along(0.6f);
                var out_ = new float3(Random() - 0.5f, 0f, Random() - 0.5f) * 2f;
                Put(from, out_ + up * 0.4f, 0.5f, 0.9f, 3f * plume.Leak, -0.7f, 0f, 5f, -0.6f, 0.5f, spot);
            }
            else
            {
                var (from, spot) = Along(1.0f);
                var out_ = new float3(Random() - 0.5f, 0f, Random() - 0.5f) * 3f;
                Put(from, out_ + up * 1.2f, 0.8f, 1.6f, 4f * plume.Dust, 0.15f, 0f, 5f, -1.2f, 0.6f, spot);
            }
        }

        // (A blast: thrown out at once, as it goes off.)
        if (plume.Blast > 0.9f && !e.Burst)
        {
            e.Burst = true;
            for (var k = 0; k < 80; k++)
            {
                var way = new float3(Random() * 2f - 1f, Random() * 1.2f, Random() * 2f - 1f);
                var (from, spot) = Along(1.5f);
                Put(from, way * 14f + up * 6f, 2.2f, 3.5f, 14f, 0.9f, 1f, 7f, 5f, 1f, spot);
            }
        }
        else if (plume.Blast < 0.5f)
            e.Burst = false;
    }

    /// Every chunk on by dt: falling, hardly slowed by the air (the bigger the less); on its way down from the top of its arc it breaks up,
    /// shrinking and fading as it falls, gone by the time it's back down to the snow.
    private void Fly(float dt)
    {
        var (windX, windZ) = Sim.Weather.Now.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        _chunkViews.Clear();
        // (The spent ones packed down in one pass, oldest first still.)
        var kept = 0;
        for (var i = 0; i < _chunks.Count; i++)
        {
            var c = _chunks[i];
            c.Age += dt;
            // (Its plow's bow wave: the air pushed aside round the vehicle carries the light spindrift, hardly a heavy chunk; neither goes
            // into the vehicle, each glancing off along it.)
            var bow = c.Bow != 0 && _bows.TryGetValue(c.Bow, out var plow) ? plow : (SnowSpray?)null;
            var air = bow is { } b ? wind + BowAir(c.X, c.Y, c.Z, b) : wind;
            c.Velocity += new float3(0f, -9.81f * dt, 0f) + (air - c.Velocity) * MathF.Min(1f, dt * c.Drag / c.Radius);
            c.X += c.Velocity.X * dt;
            c.Y += c.Velocity.Y * dt;
            c.Z += c.Velocity.Z * dt;
            if (bow is { } body)
                OutOfBody(ref c.X, ref c.Y, ref c.Z, ref c.Velocity, body);
            c.Top = Math.Max(c.Top, c.Y);
            if (c.Age >= c.Life || (c.Y < c.Floor && c.Velocity.Y < 0f))
                continue;

            _chunks[kept++] = c;
        }

        _chunks.RemoveRange(kept, _chunks.Count - kept);

        foreach (var c in _chunks)
        {
            // (How far down it's come from its top towards the snow, as a share of the drop: rising, none.)
            var fallen = c.Velocity.Y < 0f ? (float)Math.Clamp((c.Top - c.Y) / Math.Max(c.Top - c.Floor, 0.3), 0.0, 1.0) : 0f;
            var left = 1f - fallen;
            _chunkViews.Add(new SnowChunk(c.X, c.Y, c.Z, c.Radius * (0.15f + 0.85f * left), c.Seed, left));
        }
        _chunkViews.AddRange(_heaps);
    }

    /// Every puff on by dt: the air takes it (a small one slowed to it quickly, a big one more slowly, harder the faster it's going
    /// through it, so under way the plume's laid back flat), it rises while it's hot and drifts with the gusts; it grows, its smoke
    /// spreading thinner, in over its first moments and out over its last; its heat gone in about a second standing, sooner under way.
    private void Move(float dt)
    {
        // (Past the most there may be, the oldest go, at once; then the spent ones, packed down in one pass, oldest first still.)
        if (_puffs.Count > MaxPuffs)
            _puffs.RemoveRange(0, _puffs.Count - MaxPuffs);
        _sprayPuffs = 0;
        _dustPuffs = 0;
        var kept = 0;
        for (var i = 0; i < _puffs.Count; i++)
        {
            var p = _puffs[i];
            p.Age += dt;
            if (p.Age >= p.Life)
                continue;

            if (p.Dust)
                _dustPuffs++;
            else if (p.Loose > 0f)
                _sprayPuffs++;

            var radius = p.Radius0 + p.Growth * MathF.Pow(p.Age, 0.75f);
            var still = p.Drift + new float3(0f, p.Lift * MathF.Exp(-p.Age / (p.RiseFade > 0f ? p.RiseFade : 3f)) + 0.1f, 0f);
            // (A plow's powder: the air round its vehicle's nose is pushed up and aside ahead of it, and carries the powder with it.)
            var bow = p.Bow != 0 && _bows.TryGetValue(p.Bow, out var plow) ? plow : (SnowSpray?)null;
            if (bow is { } b)
                still += BowAir(p.X, p.Y, p.Z, b);
            var through = still - p.Velocity;
            var drag = (p.RiseFade > 0f ? p.Drag : 1.8f) / (1f + radius * 0.6f) * (1f + Length(through) / 5f) * (1f - p.Loose);
            p.Velocity += through * MathF.Min(1f, drag * dt);
            if (p.Ceiling != 0.0)
            {
                // (A plow's cloud stopped rising as its top nears its ceiling, and what's over settled back down under it: it fills out
                // there, not higher.)
                var over = (float)(p.Y + radius * 0.6 - p.Ceiling);
                if (over > -1f && p.Velocity.Y > 0f)
                    p.Velocity.Y *= Math.Clamp(-over, 0f, 1f);
                if (over > 0f)
                    p.Y -= over * MathF.Min(1f, dt * 2f);
            }

            p.X += p.Velocity.X * dt;
            p.Y += p.Velocity.Y * dt;
            p.Z += p.Velocity.Z * dt;
            if (bow is { } body)
                OutOfBody(ref p.X, ref p.Y, ref p.Z, ref p.Velocity, body);

            var thin = p.Radius0 / radius;
            var fade = Math.Clamp(p.Age / 0.1f, 0f, 1f) * (1f - Smooth(p.Life * 0.3f, p.Life, p.Age));
            p.Radius = radius;
            p.Density = p.Density0 * thin * thin * fade;
            p.Heat = p.Heat0 * Math.Clamp(p.Age / 0.05f, 0f, 1f) * MathF.Exp(-p.Age / p.HeatLife);
            _puffs[kept++] = p;
        }
        _puffs.RemoveRange(kept, _puffs.Count - kept);
    }

    /// The bow wave round a plow's vehicle: potential flow past a blunt body, the textbook model of the air ahead of a train's nose (its
    /// pressure wave): a 3D Rankine half-body, a point source in the stream the vehicle makes going through still air. The source puts out
    /// m = U R^2 / 4 (U the vehicle's speed), so the body it shapes, its stagnation point R/2 ahead of the source, swells to radius R far
    /// behind it: ϖ^2 = R^2 (1 + cos θ) / 2, ϖ how far from its axis, θ from straight back. Mirrored in the ground (the method of images: the
    /// source on the ground's its own image), so the half above it is the vehicle's: stretched to R 1 across its half width and up its roof
    /// (each BowMargin over the body, so it wraps it), along BowNose metres. Its stagnation point BowAhead ahead of the leading end: a car's
    /// or an engine's end is blunt, full width and height at its face, and the air it pushes ahead of it splits that far out, so the body's
    /// near its full size by the face. (Started at the face, the first metres of a car and an engine's short hood stood out of it.) Squared
    /// off across (ϖ a superellipse's, BowSquare), as a car's sides and roof are: round, at half height it lay inside a car's sides. Its
    /// shape the same at any speed, as potential flow's is (and a train's air very nearly is); what the speed changes is how late the
    /// powder, thrown harder, turns with it. In the ground's frame the air moves only by the source: m r / |r|^3, out from it and up over the
    /// nose ahead of the vehicle.
    private const float BowNose = 0.95f, BowAhead = 0.8f, BowMargin = 1.08f, BowSquare = 6f;

    /// Where p lies about a plow's bow-wave source, stretched (R 1): along (forward), across, up (mirrored: how high over the source's
    /// level, and which side of it), and the metres each stretched unit is.
    private static (float X, float C, float V, float Sign, float Lx, float Lc, float Lv, float3 Up) BowFrame(double x, double y, double z, SnowSpray s)
    {
        var (lx, lc, lv) = (BowNose, s.HalfWidth * BowMargin, s.Roof * BowMargin);
        var up = new float3(0f, 1f, 0f);
        // (The source half a stretched unit behind the stagnation point, BowAhead ahead of the leading end, at its level.)
        var d = new float3((float)(x - s.At.X), (float)(y - s.At.Y), (float)(z - s.At.Z)) - s.Along * (BowAhead - 0.5f * lx);
        var v = Dot(d, up) / lv;
        return (Dot(d, s.Along) / lx, Dot(d, s.Across) / lc, MathF.Abs(v), v < 0f ? -1f : 1f, lx, lc, lv, up);
    }

    /// How far inside the bow-wave body a stretched place is: below nought inside, ϖ^2 - (1 - x / r) / 2, ϖ squared off across.
    private static float BowInside(float x, float c, float v)
    {
        var w = MathF.Pow(MathF.Pow(MathF.Abs(c), BowSquare) + MathF.Pow(MathF.Abs(v), BowSquare), 1f / BowSquare);
        var r = MathF.Sqrt(x * x + w * w);
        return r < 1e-6f ? -0.5f : w * w - 0.5f * (1f - x / r);
    }

    /// Its slope there (stretched), outward.
    private static float3 BowSlope(float x, float c, float v)
    {
        const float e = 1e-3f;
        return new float3(BowInside(x + e, c, v) - BowInside(x - e, c, v), BowInside(x, c + e, v) - BowInside(x, c - e, v),
            BowInside(x, c, v + e) - BowInside(x, c, v - e)) * (0.5f / e);
    }

    /// The air's motion at a place (the route's metres) from a plow's bow wave (metres a second, the ground's frame).
    private static float3 BowAir(double px, double py, double pz, SnowSpray s)
    {
        var (x, c, v, sign, lx, lc, lv, up) = BowFrame(px, py, pz, s);
        // (Held off the source itself, inside the body, where it'd run away.)
        var r = MathF.Max(MathF.Sqrt(x * x + c * c + v * v), 0.3f);
        var k = 0.25f / (r * r * r) * s.Speed / lx;
        var air = s.Along * (k * x * lx) + s.Across * (k * c * lc) + up * (k * v * sign * lv);
        // (Never faster than the vehicle pushes it: the source's middle, inside the body, aside.)
        var most = 1.2f * s.Speed;
        var fast = Length(air);
        return fast > most ? air * (most / fast) : air;
    }

    /// A puff or a chunk kept out of its plow's vehicle (where it is, the route's metres, and how fast it's going): where it's inside the bow-wave body (along the vehicle's length), out to the nearest of its
    /// skin, and what of its motion against the vehicle goes into it taken away, so it slides on along it, up over the nose and back over
    /// the roof and sides, rather than through them. (Powder cut at the plow, inside the body's front, goes out just ahead of it.)
    private static void OutOfBody(ref double px, ref double py, ref double pz, ref float3 velocity, SnowSpray s)
    {
        var (x, c, v, sign, lx, lc, lv, up) = BowFrame(px, py, pz, s);
        if (x * lx < -(s.Length + BowAhead - 0.5f * lx) || BowInside(x, c, v) >= 0f)
            return;

        // (Out along its slope, a few Newton steps onto the skin. Under the source's level, in the ground's mirror of it (deep snow over the
        // plow's end), not down: only along and out to the side.)
        var (x1, c1, v1) = (x, c, v);
        for (var k = 0; k < 6; k++)
        {
            var f = BowInside(x1, c1, v1);
            if (f >= 0f)
                break;
            var g = BowSlope(x1, c1, v1);
            if (sign < 0f)
                g.Z = 0f;
            var g2 = Dot(g, g);
            if (g2 < 1e-8f)
                break;
            var step = (1e-3f - f) / g2;
            (x1, c1, v1) = (x1 + g.X * step, c1 + g.Y * step, MathF.Max(v1 + g.Z * step, 0f));
        }
        var moved = s.Along * ((x1 - x) * lx) + s.Across * ((c1 - c) * lc) + up * ((v1 - v) * sign * lv);
        px += moved.X;
        py += moved.Y;
        pz += moved.Z;

        // (The skin's outward way there, back in metres.)
        var slope = BowSlope(x1, c1, v1);
        var normal = s.Along * (slope.X / lx) + s.Across * (slope.Y / lc) + up * (slope.Z * sign / lv);
        var size = Length(normal);
        if (size < 1e-6f)
            return;
        normal *= 1f / size;
        var into = Dot(velocity - s.Along * s.Speed, normal);
        if (into < 0f)
            velocity -= normal * into;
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
                // (A plow's powder and the dust joined only where they overlap: its puffs leave each at its own angle and place, so
                // the next in its chain may be metres off, and joined across that, a narrow tube arched through the cloud.)
                var reach = (p.Loose > 0f ? 1.0 : 2.5) * (p.Radius + q.Radius);
                if (dx * dx + dy * dy + dz * dz < reach * reach && (Shows(p) || Shows(q)))
                {
                    _segments.Add(new SmokeSegment(q.X, q.Y, q.Z, q.Radius, p.X, p.Y, p.Z, p.Radius, 0.5f * (p.Density + q.Density), 0.5f * (p.Soot + q.Soot),
                        0.5f * (p.Age + q.Age), 0.5f * (p.Billow + q.Billow), 0.5f * (p.Heat + q.Heat), 0.5f * (p.Blue + q.Blue)));
                    joined = true;
                }
            }

            if (!joined && Shows(p))
                _segments.Add(new SmokeSegment(p.X, p.Y, p.Z, p.Radius, p.X, p.Y, p.Z, p.Radius, p.Density, p.Soot, p.Age, p.Billow, p.Heat, p.Blue));
            _last[p.Chain] = i;
        }
    }

    private static float Length(float3 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static float Smooth(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
