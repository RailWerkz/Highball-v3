using System.Numerics;
using Highball.World;

namespace Highball.Sim;

/// Where a train's vehicles are drawn (VehiclePose): each body on its two truck pins (its middle between them, along the line from its
/// rear pin to its front, level across), each truck along the track under it, each truck's axles turned as far as its car's rolled,
/// and a coupler at each of its pulling faces; drawn back along the track by the part of its last step the clock hasn't reached yet
/// (alpha: how far it's gone into the next), so it's between its last two steps. Worked out about each car's front pin (the route's
/// metres are too big for floats), its places given back in doubles.
public static class TrainPoses
{
    public static void Add(Train train, Railway railway, double alpha, List<VehiclePose> into)
    {
        var back = (1.0 - alpha) * train.LastMoved;
        var coupler = VehicleLibrary.Coupler;
        var turnRound = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        for (var i = 0; i < train.Cars.Count; i++)
        {
            var car = train.Cars[i];
            var def = car.Def;
            var facing = car.Facing;
            var centre = train.CentreOf(i) + back;
            var (anchor, frontWay) = At(train, railway, centre - def.FrontTruck * facing);
            var (rearAt, rearWay) = At(train, railway, centre - def.RearTruck * facing);
            var rear = new Vector3((float)(rearAt.X - anchor.X), (float)(rearAt.Y - anchor.Y), (float)(rearAt.Z - anchor.Z));

            // (Its body: forward from its rear pin to its front, its origin (its middle, on the railhead) back from between them.)
            var forward = Vector3.Normalize(-rear);
            var body = Basis(forward);
            var origin = rear * 0.5f - forward * (float)((def.FrontTruck + def.RearTruck) * 0.5);
            var reach = (float)(def.Length * 0.5 - coupler.Reach);
            var height = (float)coupler.Height;
            (double, double, double) Placed(Vector3 p) => (anchor.X + p.X, anchor.Y + p.Y, anchor.Z + p.Z);

            var spin = (car.Rolled - back) * facing / Math.Max(def.WheelDiameter * 0.5, 0.1);
            into.Add(new VehiclePose(car.Livery.Model, def.Hide, def.Trucks is { } trucks ? VehicleLibrary.TruckModel(trucks) : null, coupler.Model,
                new PartPose(Placed(origin), body),
                new PartPose(anchor, Basis(frontWay * facing)),
                new PartPose(rearAt, Basis(rearWay * facing)),
                spin, spin,
                new PartPose(Placed(origin + Vector3.Transform(new Vector3(0f, height, reach), body)), body),
                new PartPose(Placed(origin + Vector3.Transform(new Vector3(0f, height, -reach), body)), body * turnRound)));
        }
    }

    /// The rail tops' middle so far back from a train's front (the route's metres), and the way the track runs there (towards the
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
