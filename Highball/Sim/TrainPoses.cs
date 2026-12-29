using System.Numerics;
using Highball.World;

namespace Highball.Sim;

/// Where a train's vehicles are drawn (VehiclePose): each body on its two truck pins (its middle between them, along the line from its
/// rear pin to its front, level across), let down by its load on its springs; each truck along the track under it, its axles turned as
/// far as its car's rolled; the cars spaced by their couplings' slack; and a coupler at each pulling face, each coupled pair swung to
/// point at each other and slid to meet, knuckle in knuckle (a train's two ends straight out). Drawn (Drawn) as it's run here (Live):
/// back along the track by the part of its last step the clock hasn't reached yet (alpha: how far it's gone into the next), so it's
/// between its last two steps, its couplings' stretch between theirs (and, a joined player's copy, by what a host's snapshot's just
/// moved it, being eased in: Train.Correction, SlackCorrection); or, another player's train in a joined player's game, as the host had it
/// a little while ago, between two of its snapshots (Between), so nothing it puts right is ever seen. Worked out about each car's front
/// pin (the route's metres are too big for floats), its places given back in doubles.
public static class TrainPoses
{
    /// A vehicle's key (VehiclePose.Key): its train's id times this, plus its place in the train; so a key over this is its train.
    public const long KeysPerTrain = 4096;

    /// How high over the rails a body rolls and pitches about on its springs (metres: about its centre plates' height).
    private const double RollCentre = 0.9;

    /// Where a train's drawn: along a path, so far back from its front (metres), each coupling stretched so far (metres), its wheels
    /// turned as if it had rolled so much less than it has (metres).
    public readonly record struct Drawn(TrackPath Path, double Back, double[] Slack, double Spin);

    /// Drawn as it's run here: between its last two steps (alpha: how far the clock's gone into the next), back by what a host's
    /// snapshot's still being eased in by (Train.Correction, SlackCorrection).
    public static Drawn Live(Train train, double alpha)
    {
        var back = (1.0 - alpha) * train.LastMoved + train.Correction;
        var slack = new double[train.Extension.Length];
        for (var k = 0; k < slack.Length; k++)
            slack[k] = train.ExtensionBefore[k] + (train.Extension[k] - train.ExtensionBefore[k]) * alpha + train.SlackCorrection[k];
        return new Drawn(train.Path, back, slack, back);
    }

    /// Drawn as the host had it at one of its steps (shown: HostClock.Shown, a little behind it), between the two snapshots either side
    /// (Train.Heard): its front's place and each coupling's stretch as far between theirs as that step is, along a path spanning
    /// both. Past the newest, it's drawn towards where this copy has it now (it's at the host's step liveAt): run on, not yet put
    /// right; before the oldest, at the oldest. Nothing heard yet, as it's run here (alpha).
    public static Drawn Between(Train train, Railway railway, double shown, int liveAt, double alpha)
    {
        var heard = train.Heard;
        if (heard.Count == 0)
            return Live(train, alpha);
        Heard a, b;
        if (shown <= heard[0].At)
            a = b = heard[0];
        else
        {
            var k = heard.FindLastIndex(h => h.At <= shown);
            a = heard[k];
            b = k + 1 < heard.Count ? heard[k + 1] : liveAt > a.At ? new Heard(liveAt, train.Path, train.Odometer, train.Extension) : a;
        }

        var f = b.At > a.At ? Math.Clamp((shown - a.At) / (b.At - a.At), 0.0, 1.0) : 0.0;
        var at = a.Odometer + (b.Odometer - a.Odometer) * f;
        var slack = new double[train.Extension.Length];
        for (var c = 0; c < slack.Length && c < a.Extension.Length && c < b.Extension.Length; c++)
            slack[c] = a.Extension[c] + (b.Extension[c] - a.Extension[c]) * f;
        return new Drawn(TrackPath.Spanning(railway, a.Path, b.Path), b.Odometer - at, slack, train.Odometer - at);
    }

    /// Its vehicles as it's run here (alpha: how far the clock's gone into the next step).
    public static void Add(Train train, Railway railway, double alpha, List<VehiclePose> into) => Add(train, railway, Live(train, alpha), into);

    /// Its vehicles as drawn; with its cars' bodies riding on their springs (motion: stepped for this frame, so long since the last),
    /// each body moved as its motion has it and its trucks rolled by the cross-level under them and yawed by their hunting.
    public static void Add(Train train, Railway railway, Drawn drawn, List<VehiclePose> into, CarMotion? motion = null, double dt = 0.0)
    {
        var coupler = VehicleLibrary.Coupler;
        var turnRound = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var back = drawn.Back;
        var reach = coupler.Reach;
        var first = into.Count;
        var ends = new List<((double X, double Y, double Z) Front, (double X, double Y, double Z) Rear)>();
        var slack = 0.0;
        for (var i = 0; i < train.Cars.Count; i++)
        {
            var car = train.Cars[i];
            var def = car.Def;
            var facing = car.Facing;
            if (i > 0)
                slack += drawn.Slack[i - 1];
            var centre = train.CentreOf(i) + slack + back;
            var (anchor, frontWay, frontRoll) = At(drawn.Path, railway, centre - def.FrontTruck * facing);
            var (rearAt, rearWay, rearRoll) = At(drawn.Path, railway, centre - def.RearTruck * facing);
            // (Its trucks rolled with the track's cant under each, its body between them; turned round, its right's the track's left.)
            (frontRoll, rearRoll) = (frontRoll * facing, rearRoll * facing);
            // (Its trucks a derail's put off the rails: off to the side, down on the ties, and leaning.)
            if (car.TrucksOff)
            {
                (anchor, rearAt) = (Aside(anchor, frontWay * facing, car.FrontOff), Aside(rearAt, rearWay * facing, car.RearOff));
                (frontRoll, rearRoll) = (frontRoll + (float)car.FrontOff.Roll, rearRoll + (float)car.RearOff.Roll);
            }

            var rear = new Vector3((float)(rearAt.X - anchor.X), (float)(rearAt.Y - anchor.Y), (float)(rearAt.Z - anchor.Z));

            // (Its load presses its trucks' springs further than as modelled (empty): its body let down by that, on them, bouncing as
            // it's loaded or emptied: TrainCar.Sag.)
            var sag = car.Sag;
            var forward = Vector3.Normalize(-rear);
            var body = Basis(forward, (frontRoll + rearRoll) * 0.5f);
            var origin = rear * 0.5f - forward * (float)((def.FrontTruck + def.RearTruck) * 0.5) - Vector3.UnitY * (float)sag;
            var key = train.Id * KeysPerTrain + i;
            var (frontTurn, rearTurn) = (Quaternion.Identity, Quaternion.Identity);
            if (motion is not null)
            {
                var front = CarMotion.UnderTruck(drawn.Path, railway, centre - def.FrontTruck * facing, facing);
                var under = CarMotion.UnderTruck(drawn.Path, railway, centre - def.RearTruck * facing, facing);
                var speed = (i < train.Velocity.Length ? train.Velocity[i] : 0.0) * facing;
                var riding = motion.Step(key, def, car.Lading, car.Mass, front, under, speed, EngineOf(car)?.Revs ?? 0.0, dt, car.Load * facing,
                    car.SnowAhead, car.SnowPacked);
                var (turn, move) = CarMotion.Pose(riding, RollCentre);
                origin += Vector3.Transform(move, body);
                body *= turn;
                (frontRoll, rearRoll) = (frontRoll + (float)riding.FrontLevel, rearRoll + (float)riding.RearLevel);
                (frontTurn, rearTurn) = (Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)-riding.FrontYaw),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)-riding.RearYaw));
            }

            if (car.TrucksOff)
                (frontTurn, rearTurn) = (frontTurn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)car.FrontOff.Yaw),
                    rearTurn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)car.RearOff.Yaw));

            (double, double, double) Placed(Vector3 p) => (anchor.X + p.X, anchor.Y + p.Y, anchor.Z + p.Z);
            var pivot = (float)(def.Length * 0.5 - reach);
            var height = (float)coupler.Height;
            var frontPivot = Placed(origin + Vector3.Transform(new Vector3(0f, height, pivot), body));
            var rearPivot = Placed(origin + Vector3.Transform(new Vector3(0f, height, -pivot), body));

            var spin = (car.Rolled - drawn.Spin) * facing / Math.Max(def.WheelDiameter * 0.5, 0.1);
            into.Add(new VehiclePose(key, def.Id, car.Livery.Model, def.Hide, def.Trucks is { } trucks ? VehicleLibrary.TruckModel(trucks) : null, coupler.Model,
                new PartPose(Placed(origin), body),
                new PartPose(anchor, Basis(frontWay * facing, frontRoll) * frontTurn),
                new PartPose(rearAt, Basis(rearWay * facing, rearRoll) * rearTurn),
                spin, spin,
                new PartPose(frontPivot, body),
                new PartPose(rearPivot, body * turnRound),
                sag,
                LightsOf(train, i, car.Systems?.LampBrightness ?? 1.0),
                EngineOf(car),
                VehiclePose.NumberOf(car.RoadNumber),
                Snow: car.SnowAhead > 0.0 ? new float2((float)car.SnowAhead, (float)((i < train.Velocity.Length ? train.Velocity[i] : 0.0) * facing)) : default,
                FrontDevice: car.FrontDevice, RearDevice: car.RearDevice, Length: (float)def.Length, Loads: CarLoads.Of(car),
                Traction: car.Systems is { } systems ? TractionOf(car, systems, facing) : default,
                OpenCoupler: coupler.OpenModel, FrontOpen: car.FrontKnuckleOpen, RearOpen: car.RearKnuckleOpen));
            // (Its pivots as the train has them: towards its front, and towards its rear.)
            ends.Add(facing > 0 ? (frontPivot, rearPivot) : (rearPivot, frontPivot));
        }

        // (Each pair whose air hoses are joined.)
        for (var k = 0; k + 1 < train.Cars.Count; k++)
        {
            if (!train.Hose[k])
                continue;
            var (carA, carB) = (into[first + k], into[first + k + 1]);
            var (rearA, rearB) = (train.Cars[k].Facing > 0, train.Cars[k + 1].Facing < 0);
            into[first + k] = rearA ? carA with { RearHose = (carB.Key, rearB) } : carA with { FrontHose = (carB.Key, rearB) };
            into[first + k + 1] = rearB ? carB with { RearHose = (carA.Key, rearA) } : carB with { FrontHose = (carA.Key, rearA) };
        }

        // (Each coupled pair (and an uncoupled one only while it's bunched: drawn apart, each points straight out from its car): the one at the rear of the car ahead and the one at the front of the car behind, each turned from its pivot
        // to the other's and slid out (or in) along that line to meet halfway, their knuckles overlapping as coupled ones do.)
        var closed = 2.0 * (reach - coupler.KnuckleNose);
        for (var k = 0; k + 1 < train.Cars.Count; k++)
        {
            var (a, b) = (ends[k].Rear, ends[k + 1].Front);
            var d = new Vector3((float)(b.X - a.X), (float)(b.Y - a.Y), (float)(b.Z - a.Z));
            var apart = d.Length();
            if (apart < 1e-4f || (!train.Coupled[k] && apart > closed))
                continue;
            var way = d / apart;
            var slide = (float)((apart - closed) * 0.5);
            var ahead = PoseAt(a, way * slide, Basis(way));
            var behind = PoseAt(b, -way * slide, Basis(-way));
            var (carA, carB) = (into[first + k], into[first + k + 1]);
            into[first + k] = train.Cars[k].Facing > 0 ? carA with { RearCoupler = ahead } : carA with { FrontCoupler = ahead };
            into[first + k + 1] = train.Cars[k + 1].Facing > 0 ? carB with { FrontCoupler = behind } : carB with { RearCoupler = behind };
        }
    }

    /// A locomotive's wheels as they're seen (VehiclePose.Traction): how much they're spinning, how much of them it's sanding (LocoSystems.Sanded), the way its motors
    /// drive them along its model (+1 its front, -1 its rear, 0 not driving: so a unit turned round in a consist drives as the lead does),
    /// and how fast they turn past rolling (radians a second, its model's way): spinning, their tread runs ahead of the rail by up to
    /// SlipOverspeed (AC motors' control holding it to a creep, DC's letting it run away further), easing in as they break away and back
    /// out as they catch again (WheelSlip's own easing).
    private static float4 TractionOf(TrainCar car, LocoSystems systems, int facing)
    {
        var drive = Math.Sign(car.Load) * facing;
        var over = systems.WheelSlip * (car.Def.Ac ? AcOverspeed : DcOverspeed) / Math.Max(car.Def.WheelDiameter * 0.5, 0.1);
        return new float4((float)systems.WheelSlip, (float)systems.Sanded, drive, (float)(drive * over));
    }

    /// How far a spinning wheel's tread runs ahead of the rail, at its worst (m/s): an AC locomotive's, a DC's.
    private const double AcOverspeed = 1.5, DcOverspeed = 4.0;

    /// An engine's diesel as its exhaust shows it, while it turns (cranking, running or running down; none stopped, or for a car): its
    /// governor's setting, its load what its traction's built up to, and how far its fuel's ahead of its turbocharger's boost.
    private static VehicleEngine? EngineOf(TrainCar car) => car.Systems is { State: not EngineState.Stopped and not EngineState.Priming } systems
        ? new VehicleEngine((float)systems.Revs, (float)Math.Abs(car.Load), (float)Math.Max(systems.Fuelling - systems.Boost, 0.0))
        : null;

    /// A car's lamps as the lead's controls light them through each engine's MU headlight setup switch (Train.LampsOf), as bright as its
    /// supply lets them, on its model's own ends; its ditch lights taking turns, one side then the other, while they flash (Train.DitchSide).
    private static VehicleLights LightsOf(Train train, int car, double brightness)
    {
        var b = (float)brightness;
        float Level(Headlight h) => b * h switch { Headlight.Bright => 1f, Headlight.Medium => VehicleMeshes.Medium, Headlight.Dim => VehicleMeshes.Dim, _ => 0f };
        var (front, rear, ditch) = train.LampsOf(car);
        var side = ditch ? train.DitchSide(car) : 0;
        return new VehicleLights(Level(front), Level(rear), ditch && side <= 0 ? b : 0f, ditch && side >= 0 ? b : 0f);
    }

    /// A place on the track moved to where a truck off it is, facing its car's front's way.
    private static (double X, double Y, double Z) Aside((double X, double Y, double Z) at, Vector3 way, TruckOff truck) =>
        (at.X + way.Z * truck.Out, at.Y - truck.Drop, at.Z - way.X * truck.Out);

    private static PartPose PoseAt((double X, double Y, double Z) at, Vector3 by, Quaternion turn) => new((at.X + by.X, at.Y + by.Y, at.Z + by.Z), turn);

    /// The rail tops' middle so far back from a train's path's front (the route's metres), the way the track runs there (towards the
    /// train's front), and how far its cant rolls it (radians; plus: its right rail up, facing the train's front).
    private static ((double X, double Y, double Z) At, Vector3 Way, float Roll) At(TrackPath path, Railway railway, double fromFront)
    {
        var (leg, along) = path.At(fromFront);
        var (at, (dx, dy, dz)) = railway.Place(leg, along);
        return (at, new Vector3((float)dx, (float)dy, (float)dz), (float)Railway.Roll(leg, along));
    }

    /// The turn that faces a model's +z along a way, its +y as near up as that lets it be, rolled about the way so far (radians; plus:
    /// its right side up, as a canted curve leans it).
    internal static Quaternion Basis(Vector3 forward, float roll = 0f)
    {
        var up = Vector3.Normalize(Vector3.UnitY - forward * Vector3.Dot(forward, Vector3.UnitY));
        var across = Vector3.Cross(up, forward);
        // (Its +x is its left: rolled right side up, that goes down and up leans towards it.)
        if (roll != 0f)
        {
            var (sin, cos) = MathF.SinCos(roll);
            (across, up) = (across * cos - up * sin, up * cos + across * sin);
        }

        var m = new Matrix4x4(across.X, across.Y, across.Z, 0f, up.X, up.Y, up.Z, 0f, forward.X, forward.Y, forward.Z, 0f, 0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}

/// Where a train was at one of the host's steps, as a snapshot gave it (Train.Heard): its path, how far its front had gone
/// (Train.Odometer), and each coupling's stretch.
public sealed record Heard(int At, TrackPath Path, double Odometer, double[] Extension);
