using Highball.Sim;

namespace Highball.World;

/// A vehicle going fast enough to stir the air this frame (VehicleMeshes.Wakes), for the plants it pushes (PlantWind) and the leaves it
/// picks up (TrainLeaves): its leading and trailing ends (the route's metres, at its couplers, as it's going), which way it's going (a unit
/// vector), how fast (metres a second), and whether it's the last of its train going that way (its wake's left behind it).
public readonly record struct TrainWake((double X, double Y, double Z) Lead, (double X, double Y, double Z) Trail, float3 Going, float Speed, bool Last);

/// The leaves a train picks up as it passes (drawn by Particles with the plows' chunks): lifted off the track's sides along each
/// vehicle going fast enough, more the faster and the more trees stand there (the land cover's canopy), most in the autumn, none while it's
/// snowing or any snow's lying; carried along in its slipstream and swirled in the wake behind its last vehicle, on the weather's wind, falling as a leaf
/// does (slowly, fluttering), and settling where they land, to fade there. A train is taken as the line of its vehicles, not their shapes.
/// Its cost is the leaves', at most MostLeaves, kept only near the camera.
public sealed class TrainLeaves
{
    /// The most leaves in the air or lying at once (Particles makes room for them).
    public const int MostLeaves = 1000;

    /// How fast a train has to go to lift any (metres a second: 20 mph), and to lift all it will (30 mph); plant_wind.glsl's the same.
    private const float LiftFrom = 8.9f, LiftFull = 13.4f;

    /// How many leaves a vehicle lifts each second for each metre of its length, in full canopy, in the autumn, at 25 m/s (more as the
    /// square of its speed past that, as the air it pushes), and how much of that out of leaf season (the year's dead ones).
    private const float PerMetre = 0.5f, OutOfSeason = 0.15f;

    /// How near the camera leaves are lifted and kept (metres).
    private const float Reach = 200f, KeptReach = 280f;

    /// Half a vehicle's width (metres), how far below its couplers the ground beside the track lies (about: where the ground's not loaded), how fast a leaf falls in
    /// still air (m/s), and how long one lasts in all (seconds) and lies before it's gone (fading over the last two).
    private const float HalfWidth = 1.6f, GroundBelow = 1.4f, FallSpeed = 0.9f, Life = 16f, LyingLife = 5f;

    /// How long a train's wake lasts behind it (seconds: as far as it goes in that long, up to WakeLongest metres).
    public const float WakeSeconds = 3f, WakeLongest = 90f;

    private struct Leaf
    {
        public double X, Y, Z;
        public float3 Velocity;
        public float Ground, Age, Lying, Size;
        public int Seed;
    }

    private readonly List<Leaf> _leaves = [];
    private readonly List<SnowChunk> _views = [];
    private readonly Random _random = new();
    private float _clock;

    /// The leaves as Particles draws them (its chunks' kind): each where it is, its size, its number (from 2048 lying still) and how much
    /// of it shows.
    public IReadOnlyList<SnowChunk> Leaves => _views;

    /// dt seconds on: leaves lifted by each wake near the camera (route metres; the origin tile, the camera's metres from it, and the
    /// ground for the canopy), and those there blown, fallen and settled.
    public void Update(IReadOnlyList<TrainWake> wakes, TerrainSource? source, Tile origin, double cx, double cz, float dt)
    {
        _views.Clear();
        if (dt <= 0f)
            return;
        dt = MathF.Min(dt, 0.1f);
        _clock = (_clock + dt) % 1000f;
        var weather = Weather.Now;
        var (windX, windZ) = weather.Wind;
        var wind = new float3((float)windX, 0f, (float)windZ);
        var (ox, oz) = (origin.I * (double)Tiles.Size, -origin.J * (double)Tiles.Size);

        if (RailWerkz.Core.Settings.Settings.Current.Particles > 0 && weather.SnowDepth < 0.005f && !weather.Snowing && source is not null)
        {
            var season = Weather.LeafSeason(Weather.Calendar().Day);
            var wet = weather.Raining ? 0.3f : 1f;
            foreach (var w in wakes)
            {
                var lift = Math.Clamp((w.Speed - LiftFrom) / (LiftFull - LiftFrom), 0f, 1f);
                if (lift <= 0f)
                    continue;
                var (mx, mz) = ((w.Lead.X + w.Trail.X) * 0.5 - ox, (w.Lead.Z + w.Trail.Z) * 0.5 - oz);
                if ((mx - cx) * (mx - cx) + (mz - cz) * (mz - cz) > Reach * Reach)
                    continue;
                var length = (float)Math.Sqrt((w.Lead.X - w.Trail.X) * (w.Lead.X - w.Trail.X) + (w.Lead.Z - w.Trail.Z) * (w.Lead.Z - w.Trail.Z));
                var canopy = Math.Clamp(source.CanopyAt(mx, mz), 0f, 1f);
                var rate = length * PerMetre * lift * MathF.Min(w.Speed * w.Speed / 625f, 2f) * canopy * (OutOfSeason + (1f - OutOfSeason) * season) * wet;
                var owed = rate * dt;
                var count = (int)owed + (_random.NextSingle() < owed - (int)owed ? 1 : 0);
                for (var k = 0; k < count; k++)
                    Lift(w, source);
            }
        }

        // (The oldest let go first, if there are too many.)
        if (_leaves.Count > MostLeaves)
            _leaves.RemoveRange(0, _leaves.Count - MostLeaves);

        for (var i = _leaves.Count - 1; i >= 0; i--)
        {
            var leaf = _leaves[i];
            leaf.Age += dt;
            var (lx, lz) = (leaf.X - ox, leaf.Z - oz);
            if (leaf.Age > Life || leaf.Lying > LyingLife || (lx - cx) * (lx - cx) + (lz - cz) * (lz - cz) > KeptReach * KeptReach)
            {
                _leaves.RemoveAt(i);
                continue;
            }

            var air = wind + TrainAir(wakes, leaf.X, leaf.Y, leaf.Z);
            if (leaf.Lying > 0f)
            {
                // (Lying, it's lifted again only by a gust of a train's air.)
                var stirred = air - wind;
                if (stirred.X * stirred.X + stirred.Z * stirred.Z > 9f)
                {
                    leaf.Lying = 0f;
                    leaf.Velocity = new float3(stirred.X * 0.3f, 1.5f + 1.5f * _random.NextSingle(), stirred.Z * 0.3f);
                }
                else
                    leaf.Lying += dt;
            }

            if (leaf.Lying <= 0f)
            {
                // (Carried by the air, quickly across, falling at its own slow pace, fluttering about it.)
                var flutter = MathF.Sin(leaf.Age * 7f + leaf.Seed) * 0.8f;
                var across = MathF.Min(dt * 2.2f, 1f);
                leaf.Velocity = new float3(
                    leaf.Velocity.X + (air.X - leaf.Velocity.X) * across + flutter * dt,
                    leaf.Velocity.Y + (air.Y - FallSpeed - leaf.Velocity.Y) * MathF.Min(dt * 2.5f, 1f),
                    leaf.Velocity.Z + (air.Z - leaf.Velocity.Z) * across + MathF.Cos(leaf.Age * 5.3f + leaf.Seed) * 0.8f * dt);
                leaf.X += leaf.Velocity.X * dt;
                leaf.Y += leaf.Velocity.Y * dt;
                leaf.Z += leaf.Velocity.Z * dt;
                if (leaf.Y <= leaf.Ground)
                {
                    leaf.Y = leaf.Ground;
                    leaf.Velocity = default;
                    leaf.Lying = 1e-3f;
                }
            }

            _leaves[i] = leaf;
            var shows = Math.Clamp((LyingLife - leaf.Lying) / 2f, 0f, 1f) * Math.Clamp((Life - leaf.Age) / 2f, 0f, 1f) * Math.Clamp(leaf.Age * 4f, 0f, 1f);
            _views.Add(new SnowChunk(leaf.X, leaf.Y + (leaf.Lying > 0f ? 0.01 : 0.0), leaf.Z, leaf.Size, leaf.Seed + (leaf.Lying > 0f ? 2048 : 0), shows));
        }
    }

    /// One leaf lifted off the ground beside a vehicle (past its ballast's toe): somewhere along it, out to one side, kicked up and along
    /// the way it's going; it'll settle back to the ground's height where it was lifted (the track's sides about level).
    private void Lift(TrainWake w, TerrainSource source)
    {
        var r = _random;
        var t = r.NextSingle();
        var across = new float3(-w.Going.Z, 0f, w.Going.X) * (r.NextSingle() < 0.5f ? -1f : 1f);
        var side = HalfWidth + 1.0f + 2.5f * r.NextSingle();
        var (x, y, z) = (w.Trail.X + (w.Lead.X - w.Trail.X) * t, w.Trail.Y + (w.Lead.Y - w.Trail.Y) * t, w.Trail.Z + (w.Lead.Z - w.Trail.Z) * t);
        (x, z) = (x + across.X * side, z + across.Z * side);
        var (gx, gz) = source.FromRoute((x, z));
        var ground = source.HasGround(gx, gz) ? source.HeightAt(gx, gz) : (float)(y - GroundBelow);
        _leaves.Add(new Leaf
        {
            X = x, Y = ground + 0.05, Z = z, Ground = ground,
            Velocity = w.Going * (w.Speed * (0.15f + 0.3f * r.NextSingle())) - across * (0.5f + r.NextSingle()) + new float3(0f, 1.5f + 2.5f * r.NextSingle(), 0f),
            // (A broadleaf's, 6 to 11 cm long; its number its shape, turn and colour.)
            Size = 0.03f + 0.025f * r.NextSingle(),
            Seed = r.Next(2048),
        });
    }

    /// The air a train's vehicles stir at a place (the route's metres; m/s, the ground's frame): dragged along beside each, the more the
    /// nearer and faster, lifting a little; and behind each train's last, its wake, dragged after it and swirling, dying away behind it.
    private float3 TrainAir(IReadOnlyList<TrainWake> wakes, double px, double py, double pz)
    {
        // (Beside a train, only its vehicle dragging hardest there (added up, the air jumped at every gap); its wake added to that.)
        var (air, beside, most) = (default(float3), default(float3), 0f);
        foreach (var w in wakes)
        {
            var lift = Math.Clamp((w.Speed - LiftFrom) / (LiftFull - LiftFrom), 0f, 1f);
            if (lift <= 0f)
                continue;
            var (ax, az) = ((float)(px - w.Trail.X), (float)(pz - w.Trail.Z));
            if (ax * ax + az * az > 150f * 150f)
                continue;
            var (lx, lz) = ((float)(w.Lead.X - w.Trail.X), (float)(w.Lead.Z - w.Trail.Z));
            var length2 = MathF.Max(lx * lx + lz * lz, 1e-3f);
            var s = (ax * lx + az * lz) / length2;
            var across = new float3(-w.Going.Z, 0f, w.Going.X);
            var side = ax * across.X + az * across.Z;
            var clear = MathF.Max(MathF.Abs(side) - HalfWidth, 0f);
            var above = (float)(py - (w.Trail.Y - GroundBelow));
            var low = 1f - Math.Clamp((above - 3f) / 3f, 0f, 1f);
            if (s >= -0.1f && s <= 1.1f)
            {
                var here = w.Speed * lift * low * MathF.Exp(-clear / 1.8f);
                if (here > most)
                    (most, beside) = (here, (w.Going * 0.55f + new float3(0f, 0.12f * MathF.Exp(-clear / 1.2f + clear / 1.8f), 0f)) * here);
            }
            else if (s < 0f && w.Last)
            {
                // (Behind it: as far back as its wake reaches, dying away as the square of how far.)
                var behind = -s * MathF.Sqrt(length2);
                var reach = MathF.Min(w.Speed * WakeSeconds, WakeLongest);
                if (behind < reach)
                {
                    var k = (1f - behind / reach) * (1f - behind / reach) * MathF.Exp(-clear / 2.5f) * w.Speed * lift * low;
                    var swirl = MathF.Sin(behind * 0.4f + _clock * 3f);
                    air += (w.Going * 0.45f + across * (MathF.Sign(side) * 0.15f * swirl) + new float3(0f, 0.12f * MathF.Cos(behind * 0.3f + _clock * 2.3f), 0f)) * k;
                }
            }
        }

        return air + beside;
    }
}
