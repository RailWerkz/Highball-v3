namespace Highball.World;

/// Where a locomotive's wheel meets a rail this frame (VehicleMeshes.Contacts), for the sparks and sand there (RailEffects): the railhead
/// under it (the route's metres), the way the locomotive drives its wheels (a unit vector: the way it's going, or standing, it faces),
/// outward across the rail (a unit vector), how fast it's going (m/s, the ground's frame), how much its wheels are spinning (0 to 1), and
/// whether a sander's aimed at it while it's sanding, and from which side (+1 from ahead of it, the way it drives: a truck's leading
/// wheels; -1 from behind: its trailing wheels, a truck having a sander at each end; 0 none).
public readonly record struct WheelContact((double X, double Y, double Z) At, float3 Way, float3 Out, float3 Moving, float Slip, float Sands);

/// What flies at a locomotive's wheels (drawn by Particles after the leaves): sparks where they spin on the rail, more the harder they
/// spin, flung back off the railhead against the way they're driven, glowing as they cool and falling; and sand from its sanders while
/// it's sanding, a thin stream of grains from just ahead of each truck's leading wheels down onto the railhead where they meet it, carried
/// along with the locomotive. Each kept a frame's travel too, so it's drawn streaked along it. Their cost is theirs alone: at most
/// MostSparks and MostGrains, only near the camera (VehicleMeshes.ContactReach).
public sealed class RailEffects
{
    public const int MostSparks = 1200, MostGrains = 600;

    /// How many sparks a wheel throws a second at full spin, and how long one lasts (seconds, the longest).
    private const float SparksPerSecond = 170f, SparkLife = 0.55f;

    /// How many grains a sander drops a second, where its nozzle is from the railhead under its wheel (metres ahead and up), how fast
    /// the sand leaves it (m/s, down and back towards the wheel), and a grain's size (metres across, about).
    private const float GrainsPerSecond = 140f, NozzleAhead = 0.45f, NozzleUp = 0.3f, NozzleSpeed = 2.2f, GrainSize = 0.0018f;

    private const float Gravity = 9.81f;

    /// A spark's or grain's place, its velocity, where it was a frame ago, the railhead's height under where it started (a grain goes
    /// no lower; a spark bounces off it once), its age and life, and its number.
    private struct Bit
    {
        public double X, Y, Z;
        public double PX, PY, PZ;
        public float3 Velocity;
        public float Floor, Age, Life;
        public int Seed;
        public bool Bounced;
    }

    private readonly List<Bit> _sparks = [], _grains = [];
    private readonly List<(SnowChunk Now, (double X, double Y, double Z) Was)> _sparkViews = [], _grainViews = [];
    private readonly Random _random = new();
    private readonly Dictionary<int, float> _owed = [];

    /// The sparks and grains as Particles draws them: each where it is (its radius, its number, and, a spark's, how hot it still is as
    /// how much of it shows) and where it was a frame ago.
    public IReadOnlyList<(SnowChunk Now, (double X, double Y, double Z) Was)> Sparks => _sparkViews;
    public IReadOnlyList<(SnowChunk Now, (double X, double Y, double Z) Was)> Grains => _grainViews;

    /// dt seconds on: sparks and grains made at the wheels spinning or sanded this frame, and those there moved on.
    public void Update(IReadOnlyList<WheelContact> contacts, float dt)
    {
        _sparkViews.Clear();
        _grainViews.Clear();
        if (dt <= 0f)
            return;
        dt = MathF.Min(dt, 0.05f);
        var r = _random;
        var on = RailWerkz.Core.Settings.Settings.Current.Particles > 0;
        for (var c = 0; on && c < contacts.Count; c++)
        {
            var w = contacts[c];
            var up = new float3(0f, 1f, 0f);
            if (w.Slip > 0.02f)
            {
                foreach (var _ in Owed(c * 2, SparksPerSecond * w.Slip * w.Slip * dt))
                {
                    var back = w.Way * -1f;
                    var v = w.Moving + back * ((4f + 8f * r.NextSingle()) * (0.5f + 0.5f * w.Slip)) + up * (0.3f + 2.5f * r.NextSingle())
                        + w.Out * (2f * r.NextSingle() - 0.6f);
                    var (x, y, z) = (w.At.X + back.X * 0.4, w.At.Y + 0.02, w.At.Z + back.Z * 0.4);
                    _sparks.Add(new Bit { X = x, Y = y, Z = z, PX = x, PY = y, PZ = z, Velocity = v, Floor = (float)w.At.Y,
                        Life = SparkLife * (0.35f + 0.65f * r.NextSingle()), Seed = r.Next(4096) });
                }
            }

            if (w.Sands != 0f)
            {
                foreach (var _ in Owed(c * 2 + 1, GrainsPerSecond * dt))
                {
                    var nozzle = w.Way * (NozzleAhead * w.Sands) + up * NozzleUp - w.Out * 0.02f;
                    var aim = nozzle * (-1f / MathF.Sqrt(nozzle.X * nozzle.X + nozzle.Y * nozzle.Y + nozzle.Z * nozzle.Z));
                    var spread = new float3(r.NextSingle() - 0.5f, r.NextSingle() - 0.5f, r.NextSingle() - 0.5f) * 0.35f;
                    var v = w.Moving + (aim + spread) * (NozzleSpeed * (0.8f + 0.4f * r.NextSingle()));
                    var (x, y, z) = (w.At.X + nozzle.X, w.At.Y + nozzle.Y, w.At.Z + nozzle.Z);
                    _grains.Add(new Bit { X = x, Y = y, Z = z, PX = x, PY = y, PZ = z, Velocity = v, Floor = (float)w.At.Y + 0.01f, Life = 0.6f,
                        Seed = r.Next(4096) });
                }
            }
        }

        // (The oldest let go first, if there are too many.)
        if (_sparks.Count > MostSparks)
            _sparks.RemoveRange(0, _sparks.Count - MostSparks);
        if (_grains.Count > MostGrains)
            _grains.RemoveRange(0, _grains.Count - MostGrains);

        Move(_sparks, _sparkViews, dt, true);
        Move(_grains, _grainViews, dt, false);
    }

    /// How many to make now at a place (its own number), so much owed this frame: the fraction carried on to the next.
    private IEnumerable<int> Owed(int at, float owed)
    {
        owed += _owed.GetValueOrDefault(at);
        var count = (int)owed;
        _owed[at] = owed - count;
        for (var k = 0; k < count; k++)
            yield return k;
    }

    /// Each moved on, falling (a spark slowed a little by the air, a grain hardly); a spark that reaches the railhead's height bounces
    /// off once, losing most of its speed, a grain stops there and is gone; and each one's view taken.
    private static void Move(List<Bit> bits, List<(SnowChunk, (double, double, double))> views, float dt, bool sparks)
    {
        for (var i = bits.Count - 1; i >= 0; i--)
        {
            var b = bits[i];
            b.Age += dt;
            if (b.Age > b.Life)
            {
                bits.RemoveAt(i);
                continue;
            }

            (b.PX, b.PY, b.PZ) = (b.X, b.Y, b.Z);
            var drag = sparks ? MathF.Max(1f - 1.2f * dt, 0f) : 1f;
            b.Velocity = new float3(b.Velocity.X * drag, b.Velocity.Y * drag - Gravity * dt, b.Velocity.Z * drag);
            b.X += b.Velocity.X * dt;
            b.Y += b.Velocity.Y * dt;
            b.Z += b.Velocity.Z * dt;
            if (b.Y < b.Floor - (sparks ? 0.0 : 0.02))
            {
                if (!sparks)
                {
                    bits.RemoveAt(i);
                    continue;
                }

                b.Y = b.Floor + 0.6f * (b.Floor - b.Y);
                if (b.Bounced)
                    b.Velocity = default;
                else
                    b.Velocity = new float3(b.Velocity.X * 0.4f, -b.Velocity.Y * 0.3f, b.Velocity.Z * 0.4f);
                b.Bounced = true;
            }

            bits[i] = b;
            // (A spark's heat: white-hot leaving the wheel, cooling through yellow and orange to dull red as it goes out.)
            var shows = sparks ? 1f - b.Age / b.Life : 1f;
            var radius = sparks ? 0.004f : GrainSize * (0.7f + 0.6f * (b.Seed & 255) / 255f);
            views.Add((new SnowChunk(b.X, b.Y, b.Z, radius, b.Seed, shows), (b.PX, b.PY, b.PZ)));
        }
    }
}
