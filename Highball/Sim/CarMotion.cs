using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using Highball.World;

namespace Highball.Sim;

/// How a vehicle rides: its centre of gravity's height over the rail empty and loaded (metres), its body's natural frequencies on its
/// springs (hertz: bounce, pitch, roll, lateral), how damped they are (a share of critical), and the speed its trucks start hunting at
/// empty and loaded (metres a second). Its file's Ride (Vehicle.xml: <Ride CentreOfGravity="1.6 2.1" Bounce="1.3" Pitch="1.5" Roll="0.6"
/// Lateral="0.9" Damping="0.08" Hunting="80 120" />, Hunting in km/h); what's left out is its group's (Default). Frequencies are as
/// loaded; an empty car's springs are stiffer for its mass, so its body rides quicker (Frequency).
public sealed record VehicleRide(double CgEmpty, double CgLoaded, double Bounce, double Pitch, double Roll, double Lateral, double Damping,
    double HuntingEmpty, double HuntingLoaded)
{
    /// What a vehicle of a group rides like, if its file doesn't say.
    public static VehicleRide Default(string group, VehicleKind kind) => kind == VehicleKind.Locomotive
        ? new VehicleRide(1.75, 1.75, 1.6, 1.8, 1.0, 1.1, 0.18, 45.0, 45.0)
        : group switch
        {
            "Passenger" => new VehicleRide(1.6, 1.6, 1.0, 1.2, 0.8, 0.9, 0.22, 50.0, 50.0),
            "Autoracks" => new VehicleRide(2.3, 2.5, 1.4, 1.5, 0.55, 0.8, 0.08, 24.0, 31.0),
            "WellCars" => new VehicleRide(1.3, 2.6, 1.3, 1.5, 0.5, 0.8, 0.08, 22.0, 33.0),
            "BoxCars" => new VehicleRide(1.6, 2.0, 1.3, 1.5, 0.6, 0.9, 0.08, 22.0, 33.0),
            "Reefers" => new VehicleRide(1.7, 2.0, 1.3, 1.5, 0.6, 0.9, 0.08, 22.0, 33.0),
            "CoveredHoppers" => new VehicleRide(1.5, 2.3, 1.3, 1.5, 0.55, 0.9, 0.08, 22.0, 33.0),
            "OpenHoppers" => new VehicleRide(1.3, 2.0, 1.3, 1.5, 0.65, 0.9, 0.08, 22.0, 33.0),
            "Gondolas" => new VehicleRide(1.2, 1.8, 1.3, 1.5, 0.7, 0.9, 0.08, 22.0, 33.0),
            "Flatcars" => new VehicleRide(1.1, 1.6, 1.3, 1.5, 0.75, 0.9, 0.08, 22.0, 33.0),
            "TankCars" => new VehicleRide(1.5, 2.1, 1.3, 1.5, 0.6, 0.9, 0.08, 22.0, 33.0),
            _ => new VehicleRide(1.5, 2.0, 1.3, 1.5, 0.65, 0.9, 0.08, 22.0, 33.0),
        };

    /// Its file's Ride, over its group's.
    public static VehicleRide Read(XElement? e, string group, VehicleKind kind)
    {
        var d = Default(group, kind);
        if (e is null)
            return d;
        var (cgEmpty, cgLoaded) = e.Pair("CentreOfGravity", (d.CgEmpty, d.CgLoaded));
        var (huntEmpty, huntLoaded) = e.Pair("Hunting", (d.HuntingEmpty * 3.6, d.HuntingLoaded * 3.6));
        return new VehicleRide(Math.Clamp(cgEmpty, 0.5, 4.0), Math.Clamp(cgLoaded, 0.5, 4.0), Math.Clamp(e.Number("Bounce", d.Bounce), 0.3, 5.0),
            Math.Clamp(e.Number("Pitch", d.Pitch), 0.3, 5.0), Math.Clamp(e.Number("Roll", d.Roll), 0.2, 5.0), Math.Clamp(e.Number("Lateral", d.Lateral), 0.2, 5.0),
            Math.Clamp(e.Number("Damping", d.Damping), 0.02, 1.0), Math.Max(huntEmpty / 3.6, 5.0), Math.Max(huntLoaded / 3.6, 5.0));
    }

    /// Its centre of gravity's height as loaded as it is (0 empty to 1 loaded).
    public double CgAt(double lading) => CgEmpty + (CgLoaded - CgEmpty) * Math.Clamp(lading, 0.0, 1.0);

    /// A natural frequency as it rides with so much mass on springs set for its loaded mass: quicker the lighter it is.
    public static double Frequency(double loadedHz, double mass, double loadedMass) => loadedHz * Math.Sqrt(Math.Max(loadedMass, 1.0) / Math.Max(mass, 1.0));
}

/// The cars' bodies riding on their springs, as drawn (TrainPoses), worked out here on each machine from what every machine already has
/// (the track, each train's place, speed and couplings), so it needs nothing sent: purely how it looks and feels. Each car's body is a
/// rigid body on its secondary suspension with five ways to move: bounce, pitch, roll, sideways and yaw, each a damped spring driven
/// by the track under its two trucks (TrackIrregularity: so a car's own wheelbase filters it, as a real car's does) and by what it
/// feels: roll from the sideways pull it isn't canted for (v²/R less g × cant: outward when it's too fast, inward when it's too slow,
/// more the higher its centre of gravity), pitch from its own acceleration (slack running in nods it), and a tremble from its
/// engine. Jointed rail rocks a high car at the speed its joints' spacing matches its roll (15 to 25 mph): that's the physics, not put
/// on. Each truck has its own hunting oscillator: above its critical speed (lower when it's empty or the track's worn) it grows to a
/// limit cycle at the wheels' kinematic frequency, v/2π √(λ / r₀b), swinging the truck and shaking the body. Stepped at a steady
/// 120 Hz (semi-implicit), a car's state kept by its key while it's drawn and let go when it isn't.
public sealed class CarMotion
{
    /// How often it's stepped (hertz).
    public const double Rate = 120.0;

    /// Standard gravity.
    private const double Gravity = 9.80665;

    /// A car's body (bounce up, pitch nose up, roll right side up, sideways to the right, yaw nose right: metres and radians, as the
    /// car faces) and their rates; its trucks' hunting (each truck's sideways swing, metres); its speed a step ago and its acceleration
    /// (filtered); and its floor's acceleration (as the cab seat feels it: up, forward and to the right, m/s²).
    public sealed class Body
    {
        public double Z, Zd, Pitch, PitchD, Roll, RollD, Y, Yd, Yaw, YawD;
        public double HuntFront, HuntFrontD, HuntRear, HuntRearD;
        public double LastSpeed, Accel;
        public Vector3 Floor;

        /// How far its trucks are yawed by hunting (radians).
        public double FrontYaw, RearYaw;

        /// Each truck's roll off the track's cant by the rails' cross-level under it (radians, right side up).
        public double FrontLevel, RearLevel;

        /// A jolt the cab feels this frame (m/s² of a short knock: joints, frogs, crossings, couplings, up and down; and sideways, plus
        /// to the right).
        public double Knock, KnockSide;

        /// How rough the track under it is (1 typical: TrackIrregularity.Roughness), for the cab's vibration.
        public double Roughness;

        /// The track under its leading truck a frame ago, and how fast that was changing (up and sideways), for the knocks it gives.
        public double LastUp, LastUpRate, LastSide, LastSideRate;

        /// How hard the track's usually jerking it (running RMS, up and sideways, m/s²): a knock's what stands out from that.
        public double UpUsual, SideUsual;

        /// A jolt the cab feels this frame along it (m/s², plus: thrown forward): its plow hitting deeper snow.
        public double KnockAlong;

        /// The snow its plow's cutting as it shakes the cab (0 none; 1 as hard as typical track at 60 mph does), for the cab's vibration.
        public double Shudder;

        /// The snow ahead of it lately (metres, settling over SnowSettle), and whether it's met a rise in it it's jolted for already.
        public double SnowSeen;
        public bool InDrift;
        public bool Seen;
    }

    private readonly Dictionary<long, Body> _bodies = [];
    private double _owed;
    private int _steps;

    /// How far its time's run (seconds), for the engines' tremble.
    private double _clock;

    /// A car's body, as last worked out (none: not drawn).
    public Body? Of(long key) => _bodies.GetValueOrDefault(key);

    /// A frame begun, so long after the last: how many steps every car takes this frame.
    public void Begin(double dt)
    {
        _owed = Math.Min(_owed + Math.Max(dt, 0.0), 0.25);
        _steps = (int)(_owed * Rate);
        _owed -= _steps / Rate;
        _clock += dt;
        foreach (var body in _bodies.Values)
            body.Seen = false;
    }

    /// The frame finished: cars not drawn this frame let go.
    public void End()
    {
        foreach (var (key, body) in _bodies)
            if (!body.Seen)
                _bodies.Remove(key);
    }

    /// The track under one truck as the car facing it feels it: its rails' heights off design (up), cross-level (right rail less left),
    /// alignment (to the right), how sharply it curves (plus: to the right) and its cant's roll (right side up, radians), and how rough
    /// it is there (1 typical).
    public readonly record struct Under(double Vertical, double CrossLevel, double Alignment, double Curvature, double Cant, double Roughness);

    /// The track under a truck so far back from a train's path's front, as a car facing so (+1: the train's front's way) feels it.
    public static Under UnderTruck(TrackPath path, Railway railway, double fromFront, int facing)
    {
        var (leg, along) = path.At(fromFront);
        var segment = leg.Segment;
        var onSegment = leg.Forward ? along : leg.Length - along;
        var sample = railway.Irregularity.At(segment, onSegment);
        // (The segment's own way; the leg runs towards the train's front; the car faces that or not.)
        var way = (leg.Forward ? 1.0 : -1.0) * facing;
        var t = leg.ShareAt(along);
        var (x, z) = segment.Part.At(t);
        return new Under(sample.Vertical, sample.CrossLevel * way, -sample.Alignment * way, segment.Part.CurvatureAt(t) * way,
            Railway.Roll(leg, along) * facing, TrackIrregularity.Roughness(segment, x, z));
    }

    /// How far an engine's body pitches nose up pulling at full power (radians: 0.08°, its weight shifting onto its rear truck; nose
    /// down in dynamic or backing).
    private const double PowerPitch = 0.08 * Math.PI / 180.0;

    /// How hard a truck's knock comes through to the floor (a share of how hard the track under it jerks it, m/s²), and the most.
    private const double KnockShare = 0.35, MostKnock = 3.0;

    /// Plowing: how long the snow ahead takes to count as what it's been running in (seconds); how much deeper than that (metres) it
    /// must suddenly get to jolt (off plowed track into fresh snow, into a drift), and how hard (m/s² for each metre deeper at each m/s,
    /// held between DriftLeast and DriftMost: a joint's knock is up to MostKnock); how deep and fast its shudder's at its full
    /// (ShudderDepth, ShudderSpeed), and as hard then as the track's vibration at 60 mph times ShudderMost, packed snow half as hard
    /// again; and its slow surge and heave through the floor at its full (m/s²).
    private const double SnowSettle = 0.25, DriftRise = 0.08, DriftJolt = 0.5, DriftLeast = 0.3, DriftMost = 2.0;
    private const double ShudderDepth = 1.2, ShudderSpeed = 8.0, ShudderMost = 0.8, SurgeAlong = 0.25, SurgeUp = 0.12;

    /// A car's body stepped as many times as this frame takes, from the track under its trucks, its speed (towards the way it faces),
    /// how loaded it is, its engine's revs (0 to 1; none for a car) and its traction (-1 to 1, plus pulling towards the way it faces).
    /// And the snow its plow's cutting (its leading car's: how deep ahead of it, metres, and how packed, 0 to 1; none for the rest).
    public Body Step(long key, VehicleDef def, double lading, double mass, Under front, Under rear, double speed, double revs, double dt, double power = 0.0,
        double snow = 0.0, double packed = 0.0)
    {
        if (!_bodies.TryGetValue(key, out var b))
        {
            _bodies[key] = b = new Body { LastSpeed = speed, LastUp = front.Vertical, LastSide = front.Alignment };
            (b.Roll, b.Y) = (Lean(def, lading, front, rear, speed), 0.0);
        }

        b.Roughness = front.Roughness;

        b.Seen = true;
        var ride = def.Ride;
        var loaded = def.Loads ? def.MassLoaded : def.MassEmpty;
        var spacing = Math.Max(def.TruckCentres, 1.0);
        var cg = ride.CgAt(lading);
        double W(double hz) => Math.Tau * VehicleRide.Frequency(hz, mass, loaded);
        var (wz, wp, wr, wy) = (W(ride.Bounce), W(ride.Pitch), W(ride.Roll * 1.6 / Math.Sqrt(cg)), W(ride.Lateral));
        var zeta = ride.Damping;
        var v = Math.Abs(speed);

        // (Its acceleration, smoothed over a few frames: what nods it.)
        var accel = dt > 1e-4 ? (speed - b.LastSpeed) / dt : 0.0;
        b.LastSpeed = speed;
        var jerk = accel - b.Accel;
        b.Accel += (accel - b.Accel) * Math.Min(1.0, dt * 8.0);
        b.Knock = Math.Abs(jerk) > 1.5 ? Math.Clamp(Math.Abs(jerk) * 0.1, 0.0, MostKnock) : 0.0;

        // (Knocks through its leading truck: how hard the track under it (a joint, a frog's point, a crossing's bump, a soft spot's edge)
        // jerks it up or down and sideways this frame, as the wheels follow it.)
        if (dt > 1e-4)
        {
            var (upRate, sideRate) = ((front.Vertical - b.LastUp) / dt, (front.Alignment - b.LastSide) / dt);
            var (up, side) = ((upRate - b.LastUpRate) / dt, (sideRate - b.LastSideRate) / dt);
            (b.LastUp, b.LastUpRate, b.LastSide, b.LastSideRate) = (front.Vertical, upRate, front.Alignment, sideRate);
            // (Only what stands out from the track's usual roughness is a knock: the rest is the vibration the cab has anyway.)
            var settle = Math.Min(dt * 2.0, 1.0);
            b.UpUsual = Math.Sqrt(b.UpUsual * b.UpUsual + (up * up - b.UpUsual * b.UpUsual) * settle);
            b.SideUsual = Math.Sqrt(b.SideUsual * b.SideUsual + (side * side - b.SideUsual * b.SideUsual) * settle);
            var (upOver, sideOver) = (Math.Max(Math.Abs(up) - 3.0 * b.UpUsual, 0.0), Math.Max(Math.Abs(side) - 3.0 * b.SideUsual, 0.0));
            b.Knock = Math.Max(b.Knock, Math.Clamp(upOver * KnockShare, 0.0, MostKnock));
            b.KnockSide = Math.Clamp(Math.CopySign(sideOver, side) * KnockShare, -MostKnock, MostKnock);
        }

        // (Plowing: a jolt where the snow ahead suddenly gets deeper than it's been running in (off plowed track into fresh snow, into
        // a drift), once for each rise, harder the deeper and faster: thrown forward, and a little up as the plow rides into it; and a
        // shudder while it cuts, harder the deeper, faster and more packed, through the cab's vibration and, slower, its floor. The
        // slowing and picking up again is the train's own: the snow's drag on it (Train), felt through its acceleration as anything is.)
        b.KnockAlong = 0.0;
        if (dt > 1e-4)
        {
            b.SnowSeen += (snow - b.SnowSeen) * Math.Min(1.0, dt / SnowSettle);
            var rise = snow - b.SnowSeen;
            if (!b.InDrift && rise > DriftRise && v > 0.5)
            {
                b.KnockAlong = Math.Clamp(rise * v * DriftJolt, DriftLeast, DriftMost);
                b.Knock = Math.Max(b.Knock, b.KnockAlong * 0.4);
                b.InDrift = true;
            }
            else if (b.InDrift && rise < DriftRise * 0.4)
                b.InDrift = false;
        }
        b.Shudder = snow > 0.02 ? Math.Pow(Math.Min(snow / ShudderDepth, 1.0), 0.7) * Math.Min(v / ShudderSpeed, 1.0) * ShudderMost * (1.0 + 0.5 * Math.Clamp(packed, 0.0, 1.0)) : 0.0;

        // (What its two trucks give it: the track's height, roll and line between them, how they're tipped and turned.)
        var zIn = (front.Vertical + rear.Vertical) * 0.5;
        var pitchIn = (front.Vertical - rear.Vertical) / spacing + (def.Kind == VehicleKind.Locomotive ? PowerPitch * Math.Clamp(power, -1.0, 1.0) : 0.0);
        var rollIn = (front.CrossLevel + rear.CrossLevel) * 0.5 / TrackCant.RailCentres;
        var yIn = (front.Alignment + rear.Alignment) * 0.5;
        var yawIn = (front.Alignment - rear.Alignment) / spacing;
        b.FrontLevel = front.CrossLevel / TrackCant.RailCentres;
        b.RearLevel = rear.CrossLevel / TrackCant.RailCentres;

        // (Hunting: each truck's swing grows past its critical speed, lower empty and on worn track, to its flange clearance.)
        var huntAt = (ride.HuntingEmpty + (ride.HuntingLoaded - ride.HuntingEmpty) * Math.Clamp(lading, 0.0, 1.0)) / Math.Sqrt(Math.Max(front.Roughness, 0.5));
        var conicity = Math.Clamp(0.08 * front.Roughness, 0.05, 0.3);
        var wk = Math.Max(v * Math.Sqrt(conicity / (def.WheelDiameter * 0.5 * TrackCant.RailCentres * 0.5)), 0.5);
        var mu = 2.0 * 0.12 * wk * Math.Clamp(v / Math.Max(huntAt, 1.0) - 1.0, -3.0, 0.6);
        const double clearance = 0.009;

        // (The sideways pull it isn't canted for, felt to its right; it leans away from it, more the higher it rides.)
        var unbalance = UnbalanceOf(front, rear, v);
        var lean = -unbalance / Gravity * RollPerG(cg);

        var h = 1.0 / Rate;
        for (var s = 0; s < _steps; s++)
        {
            b.Zd += (-wz * wz * (b.Z - zIn) - 2.0 * zeta * wz * b.Zd) * h;
            b.Z += b.Zd * h;
            b.PitchD += (-wp * wp * (b.Pitch - pitchIn) - 2.0 * zeta * wp * b.PitchD - b.Accel * cg / (spacing * spacing * 0.35) ) * h;
            b.Pitch += b.PitchD * h;
            b.RollD += (-wr * wr * (b.Roll - rollIn - lean) - 2.0 * zeta * wr * b.RollD) * h;
            b.Roll += b.RollD * h;
            b.Yd += (-wy * wy * (b.Y - yIn - (b.HuntFront + b.HuntRear) * 0.5) - 2.0 * zeta * wy * b.Yd) * h;
            b.Y += b.Yd * h;
            b.YawD += (-wy * wy * (b.Yaw - yawIn - (b.HuntFront - b.HuntRear) / spacing) - 2.0 * zeta * wy * b.YawD) * h;
            b.Yaw += b.YawD * h;
            Hunt(ref b.HuntFront, ref b.HuntFrontD, front.Alignment);
            Hunt(ref b.HuntRear, ref b.HuntRearD, rear.Alignment);
        }

        void Hunt(ref double x, ref double xd, double kick)
        {
            // (Van der Pol: damped below its critical speed, growing above it till the flanges stop it.)
            xd += (-wk * wk * (x - kick * 0.5) + mu * (1.0 - x * x / (clearance * clearance)) * xd) * h;
            x = Math.Clamp(x + xd * h, -clearance, clearance);
        }

        // (Its side bearings and stops: as far as a body can go.)
        (b.Roll, b.Pitch, b.Y, b.Yaw, b.Z) = (Math.Clamp(b.Roll, -0.09, 0.09), Math.Clamp(b.Pitch, -0.03, 0.03), Math.Clamp(b.Y, -0.05, 0.05),
            Math.Clamp(b.Yaw, -0.01, 0.01), Math.Clamp(b.Z, -0.06, 0.06));
        b.FrontYaw = v > 0.5 ? Math.Clamp(b.HuntFrontD / v, -0.02, 0.02) : 0.0;
        b.RearYaw = v > 0.5 ? Math.Clamp(b.HuntRearD / v, -0.02, 0.02) : 0.0;

        // (Its floor's acceleration for the cab: bounce, the push along, and sideways what's unbalanced plus its sway.)
        var tremble = revs > 0.0 ? Tremble(key, revs) : 0.0;
        // (The snow's uneven push on its plow: a slow, irregular surge along and heave, a couple of times a second.)
        var (surge, heave) = b.Shudder > 0.0
            ? (SurgeAlong * b.Shudder * (TrackIrregularity.Noise(_clock * 2.3, key * 0.1, 31) * 2.0 - 1.0),
                SurgeUp * b.Shudder * (TrackIrregularity.Noise(_clock * 3.1, key * 0.1, 37) * 2.0 - 1.0))
            : (0.0, 0.0);
        b.Floor = new Vector3((float)(-wy * wy * (b.Y - yIn) + unbalance), (float)(-wz * wz * (b.Z - zIn) + tremble + heave), (float)(b.Accel - surge));
        return b;
    }

    /// The sideways acceleration a car feels over its trucks (m/s², plus to its right): outward from its curve at its speed, less what
    /// its cant takes back.
    private static double UnbalanceOf(Under front, Under rear, double v)
    {
        var curvature = (front.Curvature + rear.Curvature) * 0.5;
        var cant = (front.Cant + rear.Cant) * 0.5;
        return -v * v * curvature - Gravity * Math.Sin(cant);
    }

    /// How far a body leans for a g of sideways pull (radians): a few degrees, more the higher it rides.
    private static double RollPerG(double cg) => 0.05 * (cg / 1.6) * (cg / 1.6);

    /// Its lean already, where it's first seen (so it doesn't swing in).
    private static double Lean(VehicleDef def, double lading, Under front, Under rear, double speed) =>
        -UnbalanceOf(front, rear, Math.Abs(speed)) / Gravity * RollPerG(def.Ride.CgAt(lading));

    /// An engine's tremble at its revs (m/s²): its diesel's firing shakes it, faster and harder as it revs, a little different each unit.
    private double Tremble(long key, double revs)
    {
        var age = 0.6 + 0.8 * TrackIrregularity.Noise(key * 0.37, 0.5, 11);
        var f = 6.0 + 10.0 * revs;
        return (0.08 + 0.25 * revs) * age * Math.Sin(Math.Tau * f * _clock + key);
    }

    /// The turn and the move a body's motion makes, as the car faces (its +x its left, +y up, +z its front): rolled and pitched about a
    /// point so high over its rails (its springs'), yawed, bounced and moved sideways.
    public static (Quaternion Turn, Vector3 Move) Pose(Body b, double rollCentre)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)-b.Yaw)
                   * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)-b.Pitch)
                   * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)-b.Roll);
        var pivot = new Vector3(0f, (float)rollCentre, 0f);
        var move = pivot - Vector3.Transform(pivot, turn) + new Vector3((float)-b.Y, (float)b.Z, 0f);
        return (turn, move);
    }
}
