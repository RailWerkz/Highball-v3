namespace Highball.Sim;

/// One car or engine in a train: what it is, its livery, whether it's turned round (its front towards the train's rear), loaded, and
/// its handbrake; and its own state as the train runs: its air brake (the brake pipe's pressure at it, its brake cylinder's), how far
/// its handbrake's taken up, how much load its traction or dynamic brake has built up (a locomotive's), and how far it's rolled.
public sealed class TrainCar(VehicleDef def)
{
    public VehicleDef Def { get; } = def;
    public int LiveryIndex { get; set; }
    public bool Flipped { get; set; }
    public bool Loaded { get; set; }
    public bool Handbrake { get; set; }

    public Livery Livery => Def.Liveries[Math.Clamp(LiveryIndex, 0, Def.Liveries.Count - 1)];
    public double Mass => Loaded && Def.Loads ? Def.MassLoaded : Def.MassEmpty;
    public bool IsLocomotive => Def.Kind == VehicleKind.Locomotive;

    /// +1 facing the train's front, -1 turned round.
    public int Facing => Flipped ? -1 : 1;

    /// Pounds per square inch, gauge.
    public double BrakePipe { get; internal set; } = Train.PipeCharged;
    public double Cylinder { get; internal set; }
    public double HandbrakeTaken { get; internal set; }
    public double Load { get; internal set; }
    public double DynamicLoad { get; internal set; }

    /// How far it's rolled along the rails, metres (+ the train's front's way): what turns its wheels.
    public double Rolled { get; internal set; }

    /// A copy of it, as made up (its state fresh).
    public TrainCar Copy() => new(Def) { LiveryIndex = LiveryIndex, Flipped = Flipped, Loaded = Loaded, Handbrake = Handbrake };
}

/// What the lead engine's driver has set, sent down the train to every engine in it (multiple unit): the reverser (+1 forward, the
/// lead's front's way; -1 reverse; 0 neutral), the throttle notch (0 idle to 8), the dynamic brake (0 to 1: on, the throttle's
/// ignored), the automatic (train) brake (0 released to 1 full service; Emergency dumps the brake pipe), the independent (the engines'
/// own) brake (0 to 1).
public sealed class TrainControls
{
    public int Reverser { get; set; }
    public int Notch { get; set; }
    public double Dynamic { get; set; }
    public double Automatic { get; set; }
    public bool Emergency { get; set; }
    public double Independent { get; set; }

    public const int Notches = 8;
}

/// A train on the track: its cars, front to rear, coupled solid, on the track it covers (TrackPath: its own length and Margin more at
/// each end, so it can be drawn up to a step behind or ahead of where it is), moving as one at its speed along
/// the rails (+ towards its front). Each step the forces on each car are added up where that car is: its engines' traction (as much as
/// their power and their wheels' grip give, built up as their load control lets it) or dynamic brake; gravity on its grade; its rolling,
/// air and curve resistance (Davis's, AREMA's curve allowance); and its brakes (its air brake's cylinder, worked by the brake pipe's
/// pressure as a reduction travels back from the lead; an engine's independent; its handbrake). What holds it back can stop it but
/// never drive it back: standing, it moves only once what's pushing it beats all that holds it.
public sealed class Train(int id, List<TrainCar> cars, TrackPath path)
{
    public int Id { get; } = id;
    public List<TrainCar> Cars { get; } = cars;
    public TrackPath Path { get; } = path;
    public TrainControls Controls { get; } = new();

    /// Metres a second along the rails, + towards its front; how far it went in its last step.
    public double Speed { get; private set; }
    public double LastMoved { get; private set; }

    /// How much track its path covers past each of its ends (metres): more than a step's travel at any speed.
    public const double Margin = 1.0;

    /// What its engines are pulling with (newtons, + towards its front) and its dynamic brakes holding back with, this step.
    public double Traction { get; private set; }
    public double Dynamic { get; private set; }

    /// Its length over its couplers, metres.
    public double Length => Cars.Sum(c => c.Def.Length);

    /// How far back from its path's front a car's middle is.
    public double CentreOf(int index)
    {
        var at = Margin;
        for (var k = 0; k < index; k++)
            at += Cars[k].Def.Length;
        return at + Cars[index].Def.Length * 0.5;
    }

    // --- The air brake (pounds per square inch, gauge). ---

    /// The brake pipe charged; a full service reduction from it, the brake cylinder's pressure for a pound of reduction (the
    /// cylinder's to the reservoir's volume), its most in service and in emergency; the engines' independent brake's most; how fast a
    /// reduction travels down the pipe (metres a second), and how fast a cylinder fills and empties (psi a second).
    public const double PipeCharged = 90.0;
    private const double FullService = 26.0, CylinderRatio = 2.5, ServiceCylinder = 64.0, EmergencyCylinder = 77.0, IndependentCylinder = 72.0;
    private const double PipeSpeed = 250.0, Fill = 15.0, EmergencyFill = 40.0, Release = 8.0;

    /// What a car's brakes hold back with at full service, as a share of its empty weight (its brake shoes' force on the wheels times
    /// their grip on them), and its handbrake's as a share of that.
    private const double BrakeShare = 0.075, HandbrakeShare = 0.6, HandbrakeSeconds = 4.0;

    // --- Traction. ---

    /// The share of an engine's power each notch asks for, idle to 8: not a straight line (its engine's speed and fuel both rise with
    /// the notch), as GE's and EMD's notch tables run.
    private static readonly double[] NotchPower = [0.0, 0.06, 0.15, 0.27, 0.40, 0.53, 0.67, 0.83, 1.0];

    /// How long its load control takes to load it from idle to full, and to take it off, seconds; its dynamic brake's.
    private const double LoadUp = 20.0, LoadDown = 4.0, DynamicUp = 5.0;

    private const double Gravity = 9.80665, KgPerTon = 907.18474, NewtonsPerPound = 4.4482216, MphPerMs = 2.2369363;

    /// Runs on for a step of h seconds.
    public void Step(double h, Railway railway)
    {
        var c = Controls;
        var leadFacing = Cars.FirstOrDefault(car => car.IsLocomotive)?.Facing ?? 1;
        var pipeTarget = c.Emergency ? 0.0 : PipeCharged - Math.Clamp(c.Automatic, 0.0, 1.0) * FullService;
        var (active, passive, inertia) = (0.0, 0.0, 0.0);
        var (traction, dynamic) = (0.0, 0.0);
        var v = Speed;
        var mph = Math.Abs(v) * MphPerMs;
        var fromFront = Margin;
        for (var i = 0; i < Cars.Count; i++)
        {
            var car = Cars[i];
            var def = car.Def;
            var centre = fromFront + def.Length * 0.5;
            fromFront += def.Length;
            var mass = car.Mass;
            inertia += mass * (car.IsLocomotive ? 1.15 : 1.05);

            // (The brake pipe at it follows the lead's as fast as a change travels back; its cylinder fills from the reduction.)
            var lag = 0.3 + centre / PipeSpeed;
            car.BrakePipe += (pipeTarget - car.BrakePipe) * (1.0 - Math.Exp(-h / lag));
            var cylinderTarget = car.BrakePipe < 40.0 ? EmergencyCylinder : Math.Clamp((PipeCharged - car.BrakePipe) * CylinderRatio, 0.0, ServiceCylinder);
            if (car.IsLocomotive)
                cylinderTarget = Math.Max(cylinderTarget, Math.Clamp(c.Independent, 0.0, 1.0) * IndependentCylinder);
            var rate = cylinderTarget > car.Cylinder ? (car.BrakePipe < 40.0 ? EmergencyFill : Fill) : Release;
            car.Cylinder += Math.Clamp(cylinderTarget - car.Cylinder, -rate * h, rate * h);
            var wound = car.Handbrake ? 1.0 : 0.0;
            car.HandbrakeTaken += Math.Clamp(wound - car.HandbrakeTaken, -h / HandbrakeSeconds, h / HandbrakeSeconds);
            var fullBrake = BrakeShare * def.MassEmpty * Gravity;
            passive += fullBrake * (car.Cylinder / ServiceCylinder + car.HandbrakeTaken * HandbrakeShare);

            // (Gravity on its grade, and how sharply the track curves under it.)
            var (leg, along) = Path.At(centre);
            var (_, way) = railway.Place(leg, along);
            active -= mass * Gravity * way.Y;

            // (Davis: rolling, journal and air resistance, pounds a ton; the curve's 0.8 lb a ton a degree.)
            var tons = mass / KgPerTon;
            var perAxle = tons / Math.Max(def.Axles, 1);
            var (b, area) = car.IsLocomotive ? (0.03, i == 0 ? 0.0024 * 120.0 : 0.0005 * 120.0) : (0.045, 0.0005 * 85.0);
            var poundsPerTon = 1.3 + 29.0 / perAxle + b * mph + area * mph * mph / (perAxle * Math.Max(def.Axles, 1));
            var degrees = 1746.4 * Railway.Curvature(leg);
            passive += (poundsPerTon + 0.8 * degrees) * tons * NewtonsPerPound;

            if (!car.IsLocomotive)
                continue;

            // (Traction: the notch's share of its power, built up as its load control lets it; its effort the least of what that power
            // gives at its speed, its rated starting effort and its wheels' grip, which falls with speed (Curtius and Kniffler).)
            var powering = c.Reverser != 0 && c.Dynamic <= 0.0 && !c.Emergency;
            var want = powering ? NotchPower[Math.Clamp(c.Notch, 0, TrainControls.Notches)] : 0.0;
            car.Load += Math.Clamp(want - car.Load, -h / LoadDown, h / LoadUp);
            var grip = def.Adhesion * mass * Gravity * (0.161 + 7.5 / (Math.Abs(v) * 3.6 + 44.0)) / (0.161 + 7.5 / 44.0);
            var effort = Math.Min(Math.Min(def.StartingEffort * car.Load, def.Power * car.Load / Math.Max(Math.Abs(v), 0.1)), grip);
            var pull = effort * c.Reverser * leadFacing;
            traction += pull;
            active += pull;

            // (Dynamic brake: its blowers' grids take what its motors make, rising from standing to full by about 7 mph, held to about
            // 27 mph, then falling as its power limit takes over.)
            var dynamicWant = c.Reverser != 0 ? Math.Clamp(c.Dynamic, 0.0, 1.0) : 0.0;
            car.DynamicLoad += Math.Clamp(dynamicWant - car.DynamicLoad, -h / DynamicUp, h / DynamicUp);
            var speed = Math.Abs(v);
            var curve = speed < 3.0 ? speed / 3.0 : speed < 12.0 ? 1.0 : 12.0 / speed;
            var holding = def.DynamicEffort * car.DynamicLoad * curve;
            dynamic += holding;
            passive += holding;
        }

        (Traction, Dynamic) = (traction, dynamic);

        // (Standing, it moves only once what's pushing it beats all that holds it; moving, what holds it can stop it but not reverse it.)
        double next;
        if (Math.Abs(v) < 1e-4)
            next = Math.Abs(active) <= passive ? 0.0 : (active - Math.Sign(active) * passive) / inertia * h;
        else
        {
            next = v + (active - Math.Sign(v) * passive) / inertia * h;
            if (Math.Sign(next) != Math.Sign(v))
                next = 0.0;
        }

        var moved = Path.Move(next * h);
        LastMoved = moved;
        Speed = Math.Abs(moved - next * h) > 1e-9 ? 0.0 : next;
        foreach (var car in Cars)
            car.Rolled += moved;
    }
}
