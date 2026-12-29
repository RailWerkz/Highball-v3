using System.Collections.Concurrent;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using Highball.World;
using Physics = BepuPhysics.Simulation;

namespace Highball.Sim;

/// A wrecked car as it's drawn: which wreck it is (its id, and its site's), the car, its model's origin (the route's metres: at the rail
/// tops' level under its middle, as a car on the track has it) and how it's turned; and what's coming off it now (each 0 to 1): fire,
/// vapour or fuel leaking, dust (thrown up as it landed, or its load spilling), and a blast going off.
public readonly record struct WreckPose(int Id, int Site, TrainCar Car, (double X, double Y, double Z) At, Quaternion Turn, float Fire = 0f, float Leak = 0f,
    float Dust = 0f, float Blast = 0f);

/// Cars off the rails (Train.Step finds them, Simulation takes them out of their trains): each a rigid body (BepuPhysics) as big as its
/// model (WreckBoxes: the box round its mesh, down to the rails), sliding, ploughing, digging in, rolling and piling up on the ground,
/// held to the cars it was coupled to by its couplers (joints that break once they're pulled apart or bent past CouplerBreaks). How hard
/// it comes off goes with how fast it was going: at a walk it just drops off the rails upright; past WreckSpeed (CurveWreckSpeed off a
/// curve) it's thrown. Wrecks near each other share a site: its own physics, its origin where it began (so its numbers stay small,
/// wherever on the map it is).
///
/// The ground under a site is made in chunks (ChunkSize square, the terrain's heights every Cell, one-sided: solid from above), only
/// those its cars are on or heading onto, each made once and let go once no car's been near it for ChunkKeeps; so a pile-up of any
/// length has ground under all of it and nothing's ever made again whole. Where the terrain isn't in yet (far from the camera, or a
/// lagging frame), a chunk lies at the rails' level where the wreck began and is made again as the real ground comes in. After every
/// physics step each car's box is checked against the ground under its corners, and one that's got into it (however it did: a hitch,
/// a hard landing) is lifted back out and its fall stopped: no car ever ends up under the ground. The physics runs at PhysicsStep, never
/// more than MostSteps a step however long the frame was (time past that's let go of, so a slow frame can't make the next slower).
///
/// The harder a car came off, the likelier what it carries comes out of it (each car's own dice: the same wreck comes out the same): an
/// open-top car's load spilling in a cloud of dust (a covered one's less often), a tank car breached and leaking, a locomotive's fuel
/// tank torn open; a leak can catch fire and burn for BurnFor, and a burning tank car may in the end go up (a pressurised one far
/// likelier), throwing the cars round it and setting those that carry fuel alight. Gentle wrecks catch fire half as often.
///
/// The track its cars plough over is torn up (Railway.Damage). A site's cleared after half an hour with nothing new in it, its torn
/// track mended with it (a crew's been). The host's: its cars' poses go to joined players in its snapshot (Shown).
public sealed class Wrecks : IDisposable
{
    /// How near a new wreck must be to an old one to share its site (metres).
    private const double SiteReach = 300.0;

    /// The ground's chunks: how big (metres) and how many cells across, how long one's kept with no car near it (seconds), how far
    /// round a car (past its own length, and ahead of it for half a second of its speed) its chunks are made, and how often that's
    /// looked at (seconds).
    private const double ChunkSize = 32.0, ChunkKeeps = 10.0, ChunkMargin = 6.0, ChunkEvery = 0.2;
    private const int ChunkCells = 16;

    /// How far under the rails' level where it began a site's ground lies where the terrain isn't known (metres: the ballast's
    /// shoulder).
    private const float UnknownBelowRail = 0.5f;

    /// How far a car's box may sink into the ground before it's lifted out (metres): contacts settle inside this; past it, it's gone in.
    private const float SinkLimit = 0.12f;

    /// The most cars a site takes before the trains coming onto its torn track are just stopped short (Realistic, Gentle).
    private const int PileUp = 20, GentlePileUp = 8;

    /// How long a site stands with nothing new in it before it's cleared (seconds).
    private const double ClearAfter = 30.0 * 60.0;

    /// How far a coupler joint's two ends may be pulled apart (metres), and how far its two cars may be bent from each other (radians:
    /// 32°), before it's broken.
    private const float JointBreaks = 0.8f, CouplerBreaks = 32f * MathF.PI / 180f;

    /// How often its sliding cars tear up the track under them (seconds), the physics' step (seconds), and the most physics steps run
    /// in one step of the simulation.
    private const double TearEvery = 0.2, PhysicsStep = 1.0 / 60.0;
    private const int MostSteps = 3;

    /// How fast a car must be going to come off thrown, not just dropped (metres a second: 25 mph on straight track, 18 mph off a
    /// curve, where it's already being flung outwards), and the slowest it's thrown at all (a walk).
    private const double DropSpeed = 2.2;

    /// Thrown off past the tuned speed on straight track (Tuning), sooner off a curve (8 m/s at the default 11.2).
    private static double WreckSpeed => Tuning.Now.WreckSpeed;
    private static double CurveWreckSpeed => Tuning.Now.WreckSpeed * (8.0 / 11.2);

    /// The ground's grip: steel sliding on ballast and dirt; steel on steel (cars against each other); and how hard the ballast and
    /// the rails' line hold a car still sliding along the track bed sideways (a share of its weight: it keeps more or less to the line,
    /// as real derailed cars do).
    private const float SlideFriction = 0.45f, SteelFriction = 0.3f, RutHold = 0.15f;

    /// A sliding car's trucks and end sills digging into the ground: how often (each a second, at its sliding speed), how hard (a share
    /// of its weight for DigFor seconds, at the end leading into the ground: so it slews, pitches and can flip), and harder at speed.
    private const double DigsPerSecond = 0.25, DigFriction = 0.6, HardDigFriction = 1.1, DigFor = 0.2, HardDigSpeed = 10.0;

    /// What comes out of a car the harder it came off (each a chance at full violence): an open-top car's load spilling, a covered
    /// one's, a tank car's breach, a locomotive's fuel tank; a tank car's leak, and a locomotive's, catching fire; and a burning tank car
    /// going up, an ordinary one's and a pressurised one's.
    private const double SpillOpen = 1.0, SpillCovered = 0.5, LeakTank = 0.35, LeakFuel = 0.25, FireTank = 0.15, FireFuel = 0.2,
        BlastTank = 0.1, BlastGas = 0.35;

    /// How long a spill throws up dust as it pours (seconds, dying away over it).
    private const double SpillDusts = 12.0;

    /// How long a fire burns (seconds: 40 minutes), how long it takes to take hold and how long it dies down over at the end; how soon a
    /// burning tank car may go up (seconds, from to), how far its blast reaches (metres), how hard it throws a car at its heart (metres
    /// a second), and how near a car carrying fuel must be to catch from it (metres).
    private const double BurnFor = 40.0 * 60.0, TakesHold = 20.0, DiesDown = 600.0, BlastFrom = 30.0, BlastTo = 300.0;
    private const float BlastReach = 40f, BlastThrow = 6f, CatchReach = 15f;

    /// What a car carries that can come out of it.
    private enum Carries { Nothing, OpenTop, Covered, Tank, Gas, Fuel }

    /// The ground's height and whether it's there in full (route metres; height not finite: not known at all).
    public Func<double, double, (double Height, bool Exact)>? Terrain { get; set; }

    /// Counts up as the terrain's heights come in (so chunks lying where it wasn't known are made again).
    public Func<int>? TerrainVersion { get; set; }

    private sealed class Wrecked
    {
        public int Id;
        public required TrainCar Car;
        public BodyHandle Body;

        /// Its shape (its hull, or its box), and that shape's corners (body metres, from its body's middle): what touches the ground.
        public TypedIndex Shape;
        public required Vector3[] Corners;

        /// Its box's half sizes; its body's middle from its model's origin (body metres: x across, y up from the rails, z ahead); and its
        /// box's middle from its body's.
        public Vector3 Half, Centre, Box;

        /// The track it came off (site metres: a place on it, and its way, level), for the bed holding it to the line.
        public Vector3 TrackAt, TrackWay;

        /// Its dice for digging in, and the dig going on now (how long left, and the push).
        public required Random Dice;
        public double DigLeft;
        public float DigShare;

        /// Where it last was all right (for putting it back if the physics ever loses it).
        public RigidPose Good;

        /// What it carries, its dice for what comes out of it, and what's coming out: dust thrown up as it landed (how thick, how
        /// long left of how long), its load spilling (how long left, and how much it'll have left), a leak (how bad, how long left),
        /// a fire (how long it's burnt, how long left), a blast to come (seconds till; not finite, none) and one going off (shown).
        public Carries Carries;
        public required Random Fate;
        public float Dust, Leak;
        public double DustLeft, DustFor, SpillLeft, SpillFor, SpillTo, LeakLeft, Burnt, FireLeft, BlastIn = double.NaN, Blasted;
    }

    private sealed class Joint
    {
        public ConstraintHandle Handle;
        public required Wrecked A, B;
        public Vector3 OffsetA, OffsetB;
    }

    private sealed class Chunk
    {
        public StaticHandle Handle;
        public TypedIndex Shape;
        public required float[] Heights;
        public bool Guessed;
        public double Touched;
    }

    private sealed class Site
    {
        public int Id;
        public (double X, double Y, double Z) Origin;
        public required Physics Physics;
        public readonly Dictionary<(int X, int Z), Chunk> Ground = [];
        public readonly List<Wrecked> Cars = [];
        public readonly List<Joint> Joints = [];
        public double Since, TearClock, ChunkClock, Clock;
        public int TerrainSeen;
    }

    private readonly BufferPool _pool = new();
    private readonly List<Site> _sites = [];
    private int _nextCar = 1, _nextSite = 1;
    private double _owed, _held;

    /// Each car still in a train that was coupled to a car now wrecked: that wreck, which of the wreck's ends it was at (its model's rear:
    /// true) and which of its own ends: when it comes off too, the two are joined again.
    private readonly Dictionary<TrainCar, (int Wreck, bool WreckRear, bool OwnRear)> _coupledTo = [];

    /// Every wrecked car as it's to be drawn: worked out each step on the host, taken from its snapshot by joined players.
    public List<WreckPose> Shown { get; } = [];

    /// Whether the site near a place is full (it's taken as many cars as it takes: PileUp).
    public bool Full(double x, double z)
    {
        var most = Tuning.Gentle ? GentlePileUp : PileUp;
        return _sites.Any(s => Near(s, x, z) && s.Cars.Count >= most);
    }

    private static bool Near(Site site, double x, double z) =>
        Math.Abs(site.Origin.X - x) < SiteReach && Math.Abs(site.Origin.Z - z) < SiteReach;

    /// A car taken off the rails into a wreck: its model's origin (route metres, at the rail tops' level), its way (its model's +z) and
    /// roll, how it's moving (metres a second), why it came off, how sharply the track curved there (1/metres, plus: bending to the
    /// car's right), and the cars it was
    /// coupled to still in its train (each, and whether it's at this car's model rear, and which of its own ends it's coupled by); the
    /// site it's in. Aside: the side it's going off to where a derail put it off (plus: its +x).
    public int Take(TrainCar car, (double X, double Y, double Z) at, Vector3 forward, float roll, Vector3 velocity, Derailment why, double curvature,
        IEnumerable<(TrainCar Car, bool MineRear, bool TheirsRear)> coupled, int aside = 0)
    {
        var site = _sites.FirstOrDefault(s => Near(s, at.X, at.Z)) ?? NewSite(at);
        site.Since = 0.0;
        forward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        var turn = TrainPoses.Basis(forward, roll);
        var (half, boxMiddle) = WreckBoxes.Of(car.Def, car.Livery.Model);
        // (Its shape: its model's hull where that's been read, so a tank car's round and another lands on its barrel, not on a flat roof
        // as wide as it at its railings' height; its box till then.)
        var middle = boxMiddle;
        TypedIndex shape;
        BodyInertia inertia;
        Vector3[] corners;
        if (WreckBoxes.HullOf(car.Def, car.Livery.Model) is { } points)
        {
            ConvexHullHelper.CreateShape(points, _pool, out var hullMiddle, out var hull);
            (shape, inertia, middle) = (site.Physics.Shapes.Add(hull), hull.ComputeInertia((float)car.Mass), hullMiddle);
            corners = [.. points.Select(p => p - hullMiddle)];
        }
        else
        {
            var box = new Box(half.X * 2f, half.Y * 2f, half.Z * 2f);
            (shape, inertia) = (site.Physics.Shapes.Add(box), box.ComputeInertia((float)car.Mass));
            corners = [.. Enumerable.Range(0, 8).Select(c => new Vector3((c & 1) == 0 ? -half.X : half.X, (c & 2) == 0 ? -half.Y : half.Y, (c & 4) == 0 ? -half.Z : half.Z))];
        }

        var place = Local(site, at);
        var centre = place + Vector3.Transform(middle, turn);

        // (How hard it comes off: nothing past a drop at a walk; thrown past WreckSpeed (sooner off a curve); seeded by the car, so the
        // same wreck comes out the same.)
        var speed = velocity.Length();
        var wreckAt = Math.Abs(curvature) > 1.0 / 2000.0 ? CurveWreckSpeed : WreckSpeed;
        var violence = (float)Math.Clamp((speed - DropSpeed) / (wreckAt - DropSpeed), 0.0, 1.5);
        var random = new Random(HashCode.Combine(car.Def.Id, car.RoadNumber, (int)why));
        var across = Vector3.Transform(Vector3.UnitX, turn);
        // (Off a curve it goes to the outside (curvature plus: the track bending to its right; its +x is its left); else either way.)
        var side = Math.Abs(curvature) > 1.0 / 2000.0 ? (curvature > 0.0 ? 1f : -1f) : random.Next(2) == 0 ? -1f : 1f;
        var angular = Vector3.Zero;
        switch (why)
        {
            case Derailment.Rolled:
                velocity += across * side * 1.2f * violence;
                angular = forward * (side * 0.9f * Math.Max(violence, 0.5f));
                break;
            case Derailment.Climbed or Derailment.Jackknifed or Derailment.Overrode:
                velocity += across * side * 1.5f * violence;
                angular = Vector3.UnitY * (side * 0.35f * violence);
                break;
            case Derailment.Derail:
                velocity += across * aside * 1.2f * violence;
                angular = Vector3.UnitY * (aside * 0.25f * violence);
                break;
            case Derailment.StringLined:
                velocity -= across * side * 1.2f * violence;
                break;
            default:
                velocity += Vector3.UnitY * 0.5f * violence;
                angular = Vector3.UnitY * ((float)random.NextDouble() - 0.5f) * 0.4f * violence;
                break;
        }

        var description = BodyDescription.CreateDynamic(new RigidPose(centre, turn), new BodyVelocity(velocity, angular), inertia,
            new CollidableDescription(shape, 0.05f, float.MaxValue, ContinuousDetection.Passive), new BodyActivityDescription(0.02f));
        var body = site.Physics.Bodies.Add(description);
        var level = new Vector3(forward.X, 0f, forward.Z);
        var wrecked = new Wrecked
        {
            Id = _nextCar++, Car = car, Body = body, Shape = shape, Corners = corners, Half = half, Centre = middle, Box = boxMiddle - middle, TrackAt = place,
            TrackWay = level.LengthSquared() > 1e-6f ? Vector3.Normalize(level) : Vector3.UnitZ, Dice = random, Good = description.Pose,
            Carries = CarriesOf(car.Def), Fate = new Random(HashCode.Combine(car.Def.Id, car.RoadNumber, (int)why, 0x5eed)),
        };
        site.Cars.Add(wrecked);
        Begin(wrecked, Math.Min(violence, 1f));

        // (Joined again to a car wrecked before it that it was coupled to; and noted for those still in its train.)
        if (_coupledTo.Remove(car, out var link) && site.Cars.FirstOrDefault(c => c.Id == link.Wreck) is { } other)
            Join(site, wrecked, link.OwnRear, other, link.WreckRear);
        foreach (var (neighbour, mineRear, theirsRear) in coupled)
            _coupledTo[neighbour] = (wrecked.Id, mineRear, theirsRear);
        Cover(site);
        Show();
        return site.Id;
    }

    private Site NewSite((double X, double Y, double Z) at)
    {
        var physics = Physics.Create(_pool, new Contacts(), new Falling(), new SolveDescription(8, 1));
        var site = new Site { Id = _nextSite++, Origin = at, Physics = physics, TerrainSeen = TerrainVersion?.Invoke() ?? 0 };
        _sites.Add(site);
        return site;
    }

    private static Vector3 Local(Site site, (double X, double Y, double Z) at) =>
        new((float)(at.X - site.Origin.X), (float)(at.Y - site.Origin.Y), (float)(at.Z - site.Origin.Z));

    /// Two wrecked cars held by their couplers: each end's knuckle, at coupler height, at its pulling face.
    private static void Join(Site site, Wrecked a, bool aRear, Wrecked b, bool bRear)
    {
        Vector3 Knuckle(Wrecked w, bool rear) =>
            new(-w.Centre.X, (float)VehicleLibrary.Coupler.Height - w.Centre.Y, (rear ? -0.5f : 0.5f) * (float)w.Car.Def.Length - w.Centre.Z);
        var (offsetA, offsetB) = (Knuckle(a, aRear), Knuckle(b, bRear));
        // (Not if their knuckles are already further apart than a joint holds: the one wrecked first has slid or tumbled off from where
        // its neighbour's just come off, and the joint's spring, pulling them together across that gap in a step, would fling them
        // before it could break.)
        var (poseA, poseB) = (site.Physics.Bodies[a.Body].Pose, site.Physics.Bodies[b.Body].Pose);
        var apart = poseA.Position + Vector3.Transform(offsetA, poseA.Orientation) - (poseB.Position + Vector3.Transform(offsetB, poseB.Orientation));
        if (apart.Length() > JointBreaks)
            return;
        var handle = site.Physics.Solver.Add(a.Body, b.Body, new BallSocket { LocalOffsetA = offsetA, LocalOffsetB = offsetB, SpringSettings = new SpringSettings(20f, 1f) });
        site.Joints.Add(new Joint { Handle = handle, A = a, B = b, OffsetA = offsetA, OffsetB = offsetB });
    }

    // --- What comes out of them ---

    /// What a car carries, from its kind and what it is: a locomotive its fuel; tank cars (pressurised ones gas); covered hoppers; and
    /// open-top cars (open hoppers, gondolas, woodchip cars).
    private static Carries CarriesOf(VehicleDef def)
    {
        if (def.Kind == VehicleKind.Locomotive)
            return Carries.Fuel;
        var type = def.Type;
        bool Has(string word) => type.Contains(word, StringComparison.OrdinalIgnoreCase);
        if (Has("tank"))
            return Has("pressur") || Has("LPG") ? Carries.Gas : Carries.Tank;
        if (Has("covered hopper"))
            return Carries.Covered;
        return Has("open") || Has("gondola") || Has("woodchip") ? Carries.OpenTop : Carries.Nothing;
    }

    /// What comes out of a car as it's wrecked, by how hard it came off (0 to 1): the dust it throws up landing, and, by its dice, its
    /// load spilling, a leak, a fire, and a blast to come.
    private static void Begin(Wrecked car, float violence)
    {
        var fate = car.Fate;
        var v = (double)violence;
        if (v > 0.2)
        {
            car.Dust = (float)v;
            car.DustFor = car.DustLeft = 3.0 + 5.0 * v;
        }

        var loaded = car.Car.Lading > 0.05;
        var spill = car.Carries switch { Carries.OpenTop => SpillOpen, Carries.Covered => SpillCovered, _ => 0.0 };
        if (loaded && fate.NextDouble() < spill * v)
        {
            car.SpillFor = car.SpillLeft = 20.0 + 40.0 * v;
            car.SpillTo = car.Car.Lading * (1.0 - v * (0.3 + 0.6 * fate.NextDouble()));
        }

        var tank = car.Carries is Carries.Tank or Carries.Gas;
        var leak = tank && loaded ? LeakTank : car.Carries == Carries.Fuel ? LeakFuel : 0.0;
        if (fate.NextDouble() < leak * v)
        {
            car.Leak = (float)(0.4 + 0.6 * v);
            car.LeakLeft = tank ? 120.0 + 600.0 * car.Car.Lading : 300.0;
            // (A fire's chance is of the car's, so it's taken as of its leak's.)
            var fire = (tank ? FireTank : FireFuel) / leak * (Tuning.Gentle ? 0.5 : 1.0);
            if (fate.NextDouble() < fire)
                Ignite(car, fate);
        }
    }

    /// A car set alight: burning for BurnFor, and a tank car, by its dice, going up some time in it.
    private static void Ignite(Wrecked car, Random fate)
    {
        if (car.FireLeft > 0.0)
            return;
        car.Burnt = 0.0;
        car.FireLeft = BurnFor;
        var blast = car.Carries switch { Carries.Tank => BlastTank, Carries.Gas => BlastGas, _ => 0.0 };
        if (fate.NextDouble() < blast)
            car.BlastIn = BlastFrom + (BlastTo - BlastFrom) * fate.NextDouble();
    }

    /// Each of a site's cars' dust, spill, leak and fire on by a step; a blast that's due going off.
    private void Burn(Site site, double seconds)
    {
        foreach (var car in site.Cars)
        {
            car.DustLeft = Math.Max(car.DustLeft - seconds, 0.0);
            if (car.SpillLeft > 0.0)
            {
                // (Its load coming out evenly over the spill.)
                var share = Math.Min(seconds / car.SpillLeft, 1.0);
                car.Car.Lading += (car.SpillTo - car.Car.Lading) * share;
                car.SpillLeft = Math.Max(car.SpillLeft - seconds, 0.0);
            }

            car.LeakLeft = Math.Max(car.LeakLeft - seconds, 0.0);
            if (car.FireLeft > 0.0)
            {
                car.Burnt += seconds;
                car.FireLeft = Math.Max(car.FireLeft - seconds, 0.0);
            }

            car.Blasted = Math.Max(car.Blasted - seconds / 3.0, 0.0);
            if (double.IsFinite(car.BlastIn))
            {
                car.BlastIn -= seconds;
                if (car.BlastIn <= 0.0)
                {
                    car.BlastIn = double.NaN;
                    if (car.FireLeft > 0.0)
                        Blast(site, car);
                }
            }
        }
    }

    /// A burning tank car going up: every car near it thrown out from it (the nearer the harder), it thrown up, and those near enough that
    /// carry fuel or a load that burns, set alight.
    private static void Blast(Site site, Wrecked car)
    {
        car.Blasted = 1.0;
        car.Leak = 0f;
        car.LeakLeft = 0.0;
        var heart = site.Physics.Bodies[car.Body].Pose.Position;
        foreach (var other in site.Cars)
        {
            var body = site.Physics.Bodies[other.Body];
            var away = body.Pose.Position - heart;
            var far = away.Length();
            if (far > BlastReach)
                continue;
            var share = 1f - far / BlastReach;
            var way = other == car || far < 0.5f ? Vector3.UnitY : Vector3.Normalize(Vector3.Normalize(away) + Vector3.UnitY * 0.5f);
            body.Awake = true;
            body.ApplyLinearImpulse(way * (BlastThrow * share * (other == car ? 1.3f : 1f) / body.LocalInertia.InverseMass));
            if (other != car && far < CatchReach && other.Carries is Carries.Tank or Carries.Gas or Carries.Fuel && other.Fate.NextDouble() < share)
                Ignite(other, other.Fate);
        }
    }

    /// What's coming off a car now, each 0 to 1: its fire (taking hold, dying down at the end), its leak (thinning at the end, and mostly
    /// burnt off while it's alight), its dust (as it landed, fading; or its load spilling) and a blast going off.
    private static (float Fire, float Leak, float Dust, float Blast) Coming(Wrecked car)
    {
        var fire = car.FireLeft > 0.0 ? (float)(Math.Min(car.Burnt / TakesHold, 1.0) * Math.Min(car.FireLeft / DiesDown, 1.0)) : 0f;
        var leak = car.LeakLeft > 0.0 ? car.Leak * (float)Math.Min(car.LeakLeft / 60.0, 1.0) * (fire > 0f ? 0.3f : 1f) : 0f;
        var landed = car.DustFor > 0.0 ? car.Dust * (float)(car.DustLeft / car.DustFor) : 0f;
        // (A load spilling throws up dust as it first pours out, dying away over SpillDusts: what follows slides out in its heap.)
        var spilled = car.SpillFor - car.SpillLeft;
        var spilling = car.SpillLeft > 0.0 ? (float)Math.Max(1.0 - spilled / SpillDusts, 0.0) * 0.6f : 0f;
        return (fire, leak, Math.Max(landed, spilling), (float)car.Blasted);
    }

    // --- The ground ---

    /// Every chunk a site's cars are on or heading onto made (those not made yet), and noted as wanted; those no car's wanted for
    /// ChunkKeeps let go; and, the terrain's heights having come in since, those lying where it wasn't known made again.
    private void Cover(Site site)
    {
        foreach (var car in site.Cars)
        {
            var body = site.Physics.Bodies[car.Body];
            var p = body.Pose.Position;
            var v = body.Velocity.Linear;
            var reach = car.Half.Z + (float)ChunkMargin;
            // (Round where it is, and where it'll be in half a second.)
            var ahead = p + v * 0.5f;
            var (lo, hi) = (Vector3.Min(p, ahead) - new Vector3(reach), Vector3.Max(p, ahead) + new Vector3(reach));
            for (var cz = ChunkOf(lo.Z, site.Origin.Z); cz <= ChunkOf(hi.Z, site.Origin.Z); cz++)
                for (var cx = ChunkOf(lo.X, site.Origin.X); cx <= ChunkOf(hi.X, site.Origin.X); cx++)
                {
                    if (!site.Ground.TryGetValue((cx, cz), out var chunk))
                        site.Ground[(cx, cz)] = chunk = MakeChunk(site, cx, cz);
                    chunk.Touched = site.Clock;
                }
        }

        var version = TerrainVersion?.Invoke() ?? 0;
        var newGround = version != site.TerrainSeen;
        site.TerrainSeen = version;
        foreach (var (key, chunk) in site.Ground.ToList())
        {
            if (site.Clock - chunk.Touched > ChunkKeeps)
            {
                DropChunk(site, chunk);
                site.Ground.Remove(key);
            }
            else if (newGround && chunk.Guessed)
            {
                DropChunk(site, chunk);
                site.Ground[key] = MakeChunk(site, key.X, key.Z);
                site.Ground[key].Touched = chunk.Touched;
            }
        }
    }

    /// Which chunk a site's coordinate is in, one way (chunks laid in the route's metres, so they line up across sites).
    private static int ChunkOf(float local, double origin) => (int)Math.Floor((local + origin) / ChunkSize);

    /// A chunk of a site's ground: the terrain's heights at its cells' corners (where they're not known, the rails' level where the
    /// wreck began, less the shoulder), as triangles solid from above.
    private Chunk MakeChunk(Site site, int cx, int cz)
    {
        const int n = ChunkCells + 1;
        const double cell = ChunkSize / ChunkCells;
        var heights = new float[n * n];
        var guessed = false;
        var (x0, z0) = (cx * ChunkSize, cz * ChunkSize);
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                var (h, exact) = Terrain?.Invoke(x0 + i * cell, z0 + j * cell) ?? (double.NaN, false);
                guessed |= !exact;
                heights[j * n + i] = double.IsFinite(h) ? (float)(h - site.Origin.Y) : -UnknownBelowRail;
            }

        _pool.Take<Triangle>(ChunkCells * ChunkCells * 2, out var triangles);
        var k = 0;
        for (var j = 0; j < ChunkCells; j++)
            for (var i = 0; i < ChunkCells; i++)
            {
                Vector3 Corner(int di, int dj) => new((float)(x0 + (i + di) * cell - site.Origin.X), heights[(j + dj) * n + i + di],
                    (float)(z0 + (j + dj) * cell - site.Origin.Z));
                var (a, b, c, d) = (Corner(0, 0), Corner(1, 0), Corner(0, 1), Corner(1, 1));
                // (Bepu's triangles are solid on the side their corners turn clockwise seen from: these, from above.)
                triangles[k++] = new Triangle(a, b, c);
                triangles[k++] = new Triangle(b, d, c);
            }

        var shape = site.Physics.Shapes.Add(new Mesh(triangles, Vector3.One, _pool));
        var handle = site.Physics.Statics.Add(new StaticDescription(Vector3.Zero, Quaternion.Identity, shape));
        return new Chunk { Handle = handle, Shape = shape, Heights = heights, Guessed = guessed, Touched = site.Clock };
    }

    private void DropChunk(Site site, Chunk chunk)
    {
        site.Physics.Statics.Remove(chunk.Handle);
        site.Physics.Shapes.RemoveAndDispose(chunk.Shape, _pool);
    }

    /// The ground's height under a site's place (site metres), as its chunks' triangles have it; where there's no chunk, the terrain's
    /// (or, not known, where an unknown chunk would lie).
    private float GroundUnder(Site site, float x, float z)
    {
        var (gx, gz) = (x + site.Origin.X, z + site.Origin.Z);
        var key = ((int)Math.Floor(gx / ChunkSize), (int)Math.Floor(gz / ChunkSize));
        if (!site.Ground.TryGetValue(key, out var chunk))
        {
            var (h, _) = Terrain?.Invoke(gx, gz) ?? (double.NaN, false);
            return double.IsFinite(h) ? (float)(h - site.Origin.Y) : -UnknownBelowRail;
        }

        const int n = ChunkCells + 1;
        const double cell = ChunkSize / ChunkCells;
        var fx = (gx - key.Item1 * ChunkSize) / cell;
        var fz = (gz - key.Item2 * ChunkSize) / cell;
        var (i, j) = (Math.Clamp((int)fx, 0, ChunkCells - 1), Math.Clamp((int)fz, 0, ChunkCells - 1));
        var (u, w) = ((float)(fx - i), (float)(fz - j));
        var (a, b, c, d) = (chunk.Heights[j * n + i], chunk.Heights[j * n + i + 1], chunk.Heights[(j + 1) * n + i], chunk.Heights[(j + 1) * n + i + 1]);
        // (The cell's two triangles split along its b-c diagonal, as MakeChunk lays them.)
        return u + w <= 1f ? a + (b - a) * u + (c - a) * w : d + (c - d) * (1f - u) + (b - d) * (1f - w);
    }

    // --- Running it ---

    /// On by a step (seconds): every site's cars moved, kept out of the ground, slid and dug in, couplers pulled too far apart or bent
    /// too far broken, the ground made where they've gone, the track under sliding cars torn up, and sites left long enough cleared.
    public void Step(double seconds, Railway railway)
    {
        if (_sites.Count == 0)
            return;
        _owed = Math.Min(_owed + seconds, PhysicsStep * MostSteps);
        var steps = 0;
        while (_owed >= PhysicsStep)
        {
            _owed -= PhysicsStep;
            steps++;
            foreach (var site in _sites)
            {
                Push(site, (float)PhysicsStep);
                site.Physics.Timestep((float)PhysicsStep);
                KeepOut(site);
            }
        }

        // (The time since the last physics step, all of it, for what runs only with one.)
        _held += seconds;
        if (steps == 0)
            return;
        seconds = _held;
        _held = 0.0;
        for (var s = _sites.Count - 1; s >= 0; s--)
        {
            var site = _sites[s];
            site.Since += seconds;
            site.Clock += seconds;
            Burn(site, seconds);
            // (Not while anything's still burning.)
            if (site.Since > ClearAfter && site.Cars.TrueForAll(c => c.FireLeft <= 0.0))
            {
                railway.Damage.Repair(site.Id);
                Drop(site);
                continue;
            }

            Break(site);
            site.ChunkClock += seconds;
            if (site.ChunkClock >= ChunkEvery)
            {
                site.ChunkClock = 0.0;
                Cover(site);
            }

            site.TearClock += seconds;
            if (site.TearClock >= TearEvery)
            {
                site.TearClock = 0.0;
                Tear(site, railway);
            }
        }

        Show();
    }

    /// The ground's pull on each car on it before a physics step: the track bed holding a car still near the line from sliding off it
    /// sideways, and now and then (more at speed) an end digging in, a hard pull at its lowest leading corner that slews and pitches it.
    private void Push(Site site, float dt)
    {
        foreach (var car in site.Cars)
        {
            var body = site.Physics.Bodies[car.Body];
            if (!body.Awake)
                continue;
            var pose = body.Pose;
            var (lowest, corner) = Lowest(site, car, pose);
            if (lowest > 0.25f)
                continue;
            var v = body.Velocity.Linear;
            var flat = new Vector3(v.X, 0f, v.Z);
            var speed = flat.Length();
            if (speed < 0.3f)
                continue;
            var mass = (float)car.Car.Mass;
            var weight = mass * 9.81f;

            // (The bed holding it to the line: within a few metres of the track it came off, its sideways slide held back.)
            var off = pose.Position - car.TrackAt;
            var acrossWay = new Vector3(-car.TrackWay.Z, 0f, car.TrackWay.X);
            if (MathF.Abs(Vector3.Dot(off, acrossWay)) < 3.0f)
            {
                var sideways = Vector3.Dot(flat, acrossWay);
                var hold = MathF.Min(MathF.Abs(sideways), RutHold * 9.81f * dt);
                body.Velocity.Linear -= acrossWay * MathF.CopySign(hold, sideways);
            }

            // (Digging in: a new dig now and then; one going on pulls back at its lowest corner, as hard as its share of its weight.)
            if (car.DigLeft <= 0.0 && car.Dice.NextDouble() < DigsPerSecond * dt * Math.Min(speed / 3.0, 2.0))
            {
                car.DigLeft = DigFor;
                car.DigShare = (float)(speed > HardDigSpeed ? HardDigFriction : DigFriction);
            }

            if (car.DigLeft > 0.0)
            {
                car.DigLeft -= dt;
                var impulse = -flat / speed * MathF.Min(car.DigShare * weight * dt, mass * speed * 0.5f);
                body.ApplyImpulse(impulse, corner - pose.Position);
            }
        }
    }

    /// A car's lowest corner over the ground (metres: less than nought, into it), and where that corner is (site metres): its shape's
    /// own corners, the same the physics has lying on the ground (its box's would stand out past a rounded car's hull and read as sunk).
    private (float Above, Vector3 Corner) Lowest(Site site, Wrecked car, RigidPose pose)
    {
        var (above, at) = (float.MaxValue, pose.Position);
        foreach (var local in car.Corners)
        {
            var p = pose.Position + Vector3.Transform(local, pose.Orientation);
            var over = p.Y - GroundUnder(site, p.X, p.Z);
            if (over < above)
                (above, at) = (over, p);
        }

        return (above, at);
    }

    /// After a physics step, every car kept out of the ground: one sunk past SinkLimit lifted back out, its fall stopped; one the physics
    /// has lost (not a number, or flung impossibly fast) put back where it last was all right, still.
    private void KeepOut(Site site)
    {
        foreach (var car in site.Cars)
        {
            var body = site.Physics.Bodies[car.Body];
            if (!body.Awake)
                continue;
            var pose = body.Pose;
            var v = body.Velocity;
            if (!Finite(pose.Position) || !Finite(v.Linear) || !Finite(v.Angular) || v.Linear.LengthSquared() > 80f * 80f || float.IsNaN(pose.Orientation.W))
            {
                body.Pose = car.Good;
                body.Velocity = default;
                body.UpdateBounds();
                continue;
            }

            var (above, _) = Lowest(site, car, pose);
            if (above < -SinkLimit)
            {
                body.Pose.Position.Y -= above;
                if (body.Velocity.Linear.Y < 0f)
                    body.Velocity.Linear.Y = 0f;
                body.UpdateBounds();
            }

            car.Good = body.Pose;
        }
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// Each coupler joint whose two ends have been pulled too far apart, or whose cars are bent too far from each other, broken.
    private static void Break(Site site)
    {
        for (var k = site.Joints.Count - 1; k >= 0; k--)
        {
            var joint = site.Joints[k];
            var (a, b) = (site.Physics.Bodies[joint.A.Body].Pose, site.Physics.Bodies[joint.B.Body].Pose);
            var apart = a.Position + Vector3.Transform(joint.OffsetA, a.Orientation) - (b.Position + Vector3.Transform(joint.OffsetB, b.Orientation));
            var (wayA, wayB) = (Vector3.Transform(Vector3.UnitZ, a.Orientation), Vector3.Transform(Vector3.UnitZ, b.Orientation));
            // (Bent: how far their lines are off from each other, either way round.)
            var bent = MathF.Acos(Math.Clamp(MathF.Abs(Vector3.Dot(wayA, wayB)), 0f, 1f));
            if (apart.Length() > JointBreaks || bent > CouplerBreaks)
            {
                site.Physics.Solver.Remove(joint.Handle);
                site.Joints.RemoveAt(k);
            }
        }
    }

    /// The track under each car still sliding (near either end of its underside), torn up.
    private static void Tear(Site site, Railway railway)
    {
        foreach (var car in site.Cars)
        {
            var body = site.Physics.Bodies[car.Body];
            if (body.Velocity.Linear.LengthSquared() < 1.0f)
                continue;
            var pose = body.Pose;
            foreach (var end in (ReadOnlySpan<float>)[-0.8f, 0.8f])
            {
                var p = pose.Position + Vector3.Transform(car.Box + new Vector3(0f, -car.Half.Y, end * car.Half.Z), pose.Orientation);
                var (x, z) = (site.Origin.X + p.X, site.Origin.Z + p.Z);
                foreach (var segment in railway.Network.SegmentsNear((x, z), 2.0))
                {
                    var along = segment.Part.NearestShare((x, z)) * segment.Part.Length;
                    railway.Damage.Tear(segment, along - 2.5, along + 2.5, site.Id);
                }
            }
        }
    }

    /// Every wrecked car's pose, for drawing and sending.
    private void Show()
    {
        Shown.Clear();
        foreach (var site in _sites)
            foreach (var car in site.Cars)
            {
                var pose = site.Physics.Bodies[car.Body].Pose;
                var origin = pose.Position - Vector3.Transform(car.Centre, pose.Orientation);
                var (fire, leak, dust, blast) = Coming(car);
                Shown.Add(new WreckPose(car.Id, site.Id, car.Car, (site.Origin.X + origin.X, site.Origin.Y + origin.Y, site.Origin.Z + origin.Z), pose.Orientation,
                    fire, leak, dust, blast));
            }
    }

    /// A wrecked car taken out of its wreck (to be put back on the track, Simulation.Rerail): its pose as it was; none if there's no such.
    public WreckPose? Take(int id)
    {
        foreach (var site in _sites)
            if (site.Cars.FirstOrDefault(c => c.Id == id) is { } car)
            {
                var pose = Shown.FirstOrDefault(p => p.Id == id);
                foreach (var joint in site.Joints.Where(j => j.A == car || j.B == car).ToList())
                {
                    site.Physics.Solver.Remove(joint.Handle);
                    site.Joints.Remove(joint);
                }

                site.Physics.Bodies.Remove(car.Body);
                site.Physics.Shapes.RemoveAndDispose(car.Shape, _pool);
                site.Cars.Remove(car);
                if (site.Cars.Count == 0)
                    Drop(site);
                Show();
                return pose;
            }

        return null;
    }

    /// A whole wreck cleared away (its cars gone), and its torn track mended if it's asked.
    public void Clear(int site, Railway railway, bool mend)
    {
        if (_sites.FirstOrDefault(s => s.Id == site) is not { } found)
            return;
        if (mend)
            railway.Damage.Repair(site);
        Drop(found);
        Show();
    }

    private void Drop(Site site)
    {
        foreach (var car in site.Cars)
            foreach (var (key, link) in _coupledTo.ToList())
                if (link.Wreck == car.Id)
                    _coupledTo.Remove(key);
        foreach (var car in site.Cars)
            site.Physics.Shapes.RemoveAndDispose(car.Shape, _pool);
        site.Physics.Dispose();
        _sites.Remove(site);
    }

    public void Dispose()
    {
        foreach (var site in _sites)
            site.Physics.Dispose();
        _sites.Clear();
        _pool.Clear();
    }

    /// Contacts between wrecked cars and the ground (steel sliding on ballast and dirt), and each other (steel on steel).
    private struct Contacts : INarrowPhaseCallbacks
    {
        public void Initialize(Physics simulation)
        {
        }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) =>
            a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic;

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            var ground = pair.A.Mobility == CollidableMobility.Static || pair.B.Mobility == CollidableMobility.Static;
            pairMaterial = new PairMaterialProperties(ground ? SlideFriction : SteelFriction, 2f, new SpringSettings(30f, 1f));
            return true;
        }

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

        public void Dispose()
        {
        }
    }

    /// Gravity on every wrecked car, and the air slowing its spin a little.
    private struct Falling : IPoseIntegratorCallbacks
    {
        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;

        public void Initialize(Physics simulation)
        {
        }

        public void PrepareForIntegration(float dt)
        {
        }

        public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
            Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
        {
            velocity.Linear.Y -= new Vector<float>(9.81f) * dt;
            var kept = Vector<float>.One - new Vector<float>(0.05f) * dt;
            velocity.Angular.X *= kept;
            velocity.Angular.Y *= kept;
            velocity.Angular.Z *= kept;
        }
    }
}

/// The box a wrecked car's body is (Wrecks): round its model's mesh (its corners' least and most each way, as the model's laid out:
/// x across, y up from the rails, z ahead), down to the rails (its trucks under it) and no longer than its pulling faces (so coupled
/// cars' boxes don't start in each other), a little inside its sides so it doesn't snag. Read from the model's file away from the
/// simulation (Prepare, as its trains are run) and kept by the file's path; until it's read, one as big as its kind usually is.
public static class WreckBoxes
{
    private static readonly ConcurrentDictionary<string, (Vector3 Min, Vector3 Max)?> Known = new();
    private static readonly ConcurrentDictionary<string, byte> Asked = new();

    /// Each model's hull's corners (model metres), read with its box; none where it has too few points to make one.
    private static readonly ConcurrentDictionary<string, Vector3[]?> Hulls = new();

    /// A model's box read, away from the simulation (once for each file).
    public static void Prepare(string model)
    {
        if (string.IsNullOrEmpty(model) || Known.ContainsKey(model) || !Asked.TryAdd(model, 0))
            return;
        Task.Run(() =>
        {
            try
            {
                var shape = ModelFile.Read(model);
                if (shape.Positions.Length == 0)
                {
                    Known[model] = null;
                    return;
                }

                var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
                foreach (var p in shape.Positions)
                {
                    var v = new Vector3(p.X, p.Y, p.Z);
                    (min, max) = (Vector3.Min(min, v), Vector3.Max(max, v));
                }

                Known[model] = (min, max);
                Hulls[model] = HullCorners(shape.Positions);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
                                         or System.Text.Json.JsonException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException
                                         or InvalidOperationException)
            {
                Known[model] = null;
            }
        });
    }

    /// The corners of the hull round a model's points: the outermost of them each of a few dozen ways (Extremes), so the hull's made
    /// from a handful of corners spread round it. (Not Bepu's hull of all its points, even thinned to one in each 10 cm cell: an open
    /// hopper's walls are thousands of points in a few flat planes, and Bepu 2.4's hull of points that many and that flat wrote past its
    /// buffers and brought the game down.)
    private static Vector3[]? HullCorners(float3[] positions)
    {
        var points = new Vector3[positions.Length];
        for (var k = 0; k < points.Length; k++)
            points[k] = new Vector3(positions[k].X, positions[k].Y, positions[k].Z);
        return Extremes(points);
    }

    /// The ways a hull's corners are looked for: to each face, edge and corner of a cube, and between them.
    private static readonly Vector3[] Ways = MakeWays();

    private static Vector3[] MakeWays()
    {
        var ways = new List<Vector3>();
        for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                for (var z = -1; z <= 1; z++)
                    if (x != 0 || y != 0 || z != 0)
                        ways.Add(Vector3.Normalize(new Vector3(x, y, z)));
        for (var axis = 0; axis < 3; axis++)
            for (var signs = 0; signs < 8; signs++)
            {
                var v = new Vector3((signs & 1) == 0 ? -1f : 1f, (signs & 2) == 0 ? -1f : 1f, (signs & 4) == 0 ? -1f : 1f);
                v = axis switch { 0 => v with { X = v.X * 2f }, 1 => v with { Y = v.Y * 2f }, _ => v with { Z = v.Z * 2f } };
                ways.Add(Vector3.Normalize(v));
            }
        return [.. ways];
    }

    /// The outermost of some points each of Ways, those within 2 cm of one kept once, as a hull's points: a few dozen at most, spread
    /// round it, safe to give Bepu's hull; none where there aren't four that aren't flat (or the points aren't all numbers).
    public static Vector3[]? Extremes(IReadOnlyList<Vector3> points)
    {
        var best = new int[Ways.Length];
        var most = new float[Ways.Length];
        Array.Fill(best, -1);
        Array.Fill(most, float.MinValue);
        for (var k = 0; k < points.Count; k++)
        {
            var p = points[k];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                continue;
            for (var w = 0; w < Ways.Length; w++)
            {
                var d = Vector3.Dot(p, Ways[w]);
                if (d > most[w])
                    (most[w], best[w]) = (d, k);
            }
        }

        var kept = new List<Vector3>();
        foreach (var k in best)
        {
            if (k < 0)
                continue;
            var p = points[k];
            if (kept.All(q => Vector3.DistanceSquared(p, q) > 0.02f * 0.02f))
                kept.Add(p);
        }
        if (kept.Count < 4)
            return null;
        // (Not flat: one stands at least 5 cm off the plane through three of them that lie furthest apart.)
        var (a, far) = (kept[0], kept.MaxBy(q => Vector3.DistanceSquared(q, kept[0])));
        var line = far - a;
        var off = kept.MaxBy(q => Vector3.Cross(line, q - a).LengthSquared());
        var normal = Vector3.Cross(line, off - a);
        var up = kept.Max(q => MathF.Abs(Vector3.Dot(normal, q - a)));
        return normal.LengthSquared() > 1e-8f && up / MathF.Sqrt(normal.LengthSquared()) > 0.05f ? [.. kept] : null;
    }

    /// A vehicle's hull (its model's, kept within its box: Of, its ends inside its couplers, and down to a hair over the rails under
    /// its trucks, as its box is), points to make it from (body metres); none till its model's been read, or where it can't be.
    public static Vector3[]? HullOf(VehicleDef def, string model)
    {
        if (!Hulls.TryGetValue(model, out var corners) || corners is null)
            return null;
        var (half, centre) = Of(def, model);
        var (lo, hi) = (centre - half, centre + half);
        var points = new Vector3[corners.Length + 4];
        for (var k = 0; k < corners.Length; k++)
            points[k] = Vector3.Clamp(corners[k], lo, hi);
        // (Under its trucks: their wheels, down at the rails, a little in from its sides.)
        var (across, ends) = (MathF.Min(half.X, 1.3f), MathF.Min(half.Z, MathF.Max((float)Math.Max(Math.Abs(def.FrontTruck), Math.Abs(def.RearTruck)) + 1.3f, 1f)));
        for (var k = 0; k < 4; k++)
            points[corners.Length + k] = new Vector3(centre.X + ((k & 1) == 0 ? -across : across), lo.Y, centre.Z + ((k & 2) == 0 ? -ends : ends));
        // (Clamped to its box, corners land on each other and on its flat faces: sorted out again before Bepu makes its hull.)
        return Extremes(points);
    }

    /// A vehicle's box (half its sizes) and its middle from its model's origin (body metres).
    public static (Vector3 Half, Vector3 Centre) Of(VehicleDef def, string model)
    {
        Prepare(model);
        var halfLength = (float)Math.Max(def.Length * 0.5 - 0.3, 2.0);
        // (What its kind usually is: a road engine's 4.6 m tall, 3.1 m wide; a car's 4.0 by 3.1.)
        var (lo, hi) = (new Vector3(-1.5f, 0f, -halfLength), new Vector3(1.5f, def.Kind == VehicleKind.Locomotive ? 4.6f : 4.0f, halfLength));
        if (Known.TryGetValue(model, out var known) && known is var (min, max)
            && max.X - min.X is > 1.5f and < 5f && max.Y > 1.5f && max.Y < 8f && max.Z - min.Z > def.Length * 0.5)
        {
            const float inset = 0.05f;
            lo = new Vector3(min.X + inset, 0f, Math.Max(min.Z, -halfLength));
            hi = new Vector3(max.X - inset, max.Y, Math.Min(max.Z, halfLength));
        }

        // (Its underside a hair over the rails, so it starts clear of them.)
        lo.Y = 0.05f;
        return ((hi - lo) * 0.5f, (hi + lo) * 0.5f);
    }
}
