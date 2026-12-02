using System.Numerics;
using Highball.World;

namespace Highball.Sim;

/// Where a train's vehicles are drawn (VehiclePose): each body on its two truck pins (its middle between them, along the line from its
/// rear pin to its front, level across), let down by its load on its springs; each truck along the track under it, its axles turned as
/// far as its car's rolled; the cars spaced by their couplings' slack; and a coupler at each pulling face, each coupled pair swung to
/// point at each other and slid to meet, knuckle in knuckle (a train's two ends straight out). Drawn back along the track by the part
/// of its last step the clock hasn't reached yet (alpha: how far it's gone into the next), so it's between its last two steps, its
/// couplings' stretch between theirs (and, a joined player's copy, by what a host's snapshot's just moved it: Train.Correction). Worked
/// out about each car's front pin (the route's metres are too big for floats), its places given back in doubles.
public static class TrainPoses
{
    /// A vehicle's key (VehiclePose.Key): its train's id times this, plus its place in the train; so a key over this is its train.
    public const long KeysPerTrain = 4096;

    public static void Add(Train train, Railway railway, double alpha, List<VehiclePose> into)
    {
        var coupler = VehicleLibrary.Coupler;
        var turnRound = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var back = (1.0 - alpha) * train.LastMoved + train.Correction;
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
                slack += train.ExtensionBefore[i - 1] + (train.Extension[i - 1] - train.ExtensionBefore[i - 1]) * alpha;
            var centre = train.CentreOf(i) + slack + back;
            var (anchor, frontWay) = At(train, railway, centre - def.FrontTruck * facing);
            var (rearAt, rearWay) = At(train, railway, centre - def.RearTruck * facing);
            var rear = new Vector3((float)(rearAt.X - anchor.X), (float)(rearAt.Y - anchor.Y), (float)(rearAt.Z - anchor.Z));

            // (Its load presses its trucks' springs further than as modelled (empty): its body let down by that, on them, bouncing as
            // it's loaded or emptied: TrainCar.Sag.)
            var sag = car.Sag;
            var forward = Vector3.Normalize(-rear);
            var body = Basis(forward);
            var origin = rear * 0.5f - forward * (float)((def.FrontTruck + def.RearTruck) * 0.5) - Vector3.UnitY * (float)sag;
            (double, double, double) Placed(Vector3 p) => (anchor.X + p.X, anchor.Y + p.Y, anchor.Z + p.Z);
            var pivot = (float)(def.Length * 0.5 - reach);
            var height = (float)coupler.Height;
            var frontPivot = Placed(origin + Vector3.Transform(new Vector3(0f, height, pivot), body));
            var rearPivot = Placed(origin + Vector3.Transform(new Vector3(0f, height, -pivot), body));

            var spin = (car.Rolled - back) * facing / Math.Max(def.WheelDiameter * 0.5, 0.1);
            into.Add(new VehiclePose(train.Id * KeysPerTrain + i, def.Id, car.Livery.Model, def.Hide, def.Trucks is { } trucks ? VehicleLibrary.TruckModel(trucks) : null, coupler.Model,
                new PartPose(Placed(origin), body),
                new PartPose(anchor, Basis(frontWay * facing)),
                new PartPose(rearAt, Basis(rearWay * facing)),
                spin, spin,
                new PartPose(frontPivot, body),
                new PartPose(rearPivot, body * turnRound),
                sag,
                LightsOf(train, i, facing, car.Systems?.LampBrightness ?? 1.0),
                EngineOf(car),
                VehiclePose.NumberOf(car.RoadNumber)));
            // (Its pivots as the train has them: towards its front, and towards its rear.)
            ends.Add(facing > 0 ? (frontPivot, rearPivot) : (rearPivot, frontPivot));
        }

        // (Each coupled pair: the one at the rear of the car ahead and the one at the front of the car behind, each turned from its pivot
        // to the other's and slid out (or in) along that line to meet halfway, their knuckles overlapping as coupled ones do.)
        var closed = 2.0 * (reach - coupler.KnuckleNose);
        for (var k = 0; k + 1 < train.Cars.Count; k++)
        {
            var (a, b) = (ends[k].Rear, ends[k + 1].Front);
            var d = new Vector3((float)(b.X - a.X), (float)(b.Y - a.Y), (float)(b.Z - a.Z));
            var apart = d.Length();
            if (apart < 1e-4f)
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

    /// An engine's diesel as its exhaust shows it, while it turns (cranking, running or running down; none stopped, or for a car): its
    /// governor's setting, its load what its traction's built up to.
    private static VehicleEngine? EngineOf(TrainCar car) => car.Systems is { State: not EngineState.Stopped and not EngineState.Priming } systems
        ? new VehicleEngine((float)systems.Revs, (float)Math.Abs(car.Load))
        : null;

    /// A car's lamps as the lead's controls light them, as bright as its supply lets them, on its model's own ends (the other way round on
    /// an engine turned round): the lead unit's headlight at the train's front and its ditch lights (lit only facing the train's front);
    /// the train's rear headlight on the rear unit (Train.RearUnit: its rearmost DP remote), or with none on the lead unit; nothing on
    /// any other car.
    private static VehicleLights LightsOf(Train train, int car, int facing, double brightness)
    {
        var (c, b, rear) = (train.Controls, (float)brightness, train.RearUnit);
        float Level(Headlight h) => b * h switch { Headlight.Bright => 1f, Headlight.Dim => VehicleMeshes.Dim, _ => 0f };
        var lead = car == train.LeadUnit;
        var (toFront, toRear) = (lead ? Level(c.Front) : 0f, car == rear || (lead && rear < 0) ? Level(c.Rear) : 0f);
        var ditch = lead && c.Ditch ? b : 0f;
        return facing > 0 ? new VehicleLights(toFront, toRear, ditch) : new VehicleLights(toRear, toFront, 0f);
    }

    private static PartPose PoseAt((double X, double Y, double Z) at, Vector3 by, Quaternion turn) => new((at.X + by.X, at.Y + by.Y, at.Z + by.Z), turn);

    /// The rail tops' middle so far back from a train's path's front (the route's metres), and the way the track runs there (towards the
    /// train's front).
    private static ((double X, double Y, double Z) At, Vector3 Way) At(Train train, Railway railway, double fromFront)
    {
        var (leg, along) = train.Path.At(fromFront);
        var (at, (dx, dy, dz)) = railway.Place(leg, along);
        return (at, new Vector3((float)dx, (float)dy, (float)dz));
    }

    /// The turn that faces a model's +z along a way, its +y as near up as that lets it be (no lean).
    private static Quaternion Basis(Vector3 forward)
    {
        var up = Vector3.Normalize(Vector3.UnitY - forward * Vector3.Dot(forward, Vector3.UnitY));
        var across = Vector3.Cross(up, forward);
        var m = new Matrix4x4(across.X, across.Y, across.Z, 0f, up.X, up.Y, up.Z, 0f, forward.X, forward.Y, forward.Z, 0f, 0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
