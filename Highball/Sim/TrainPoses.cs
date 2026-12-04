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

    public static void Add(Train train, Railway railway, Drawn drawn, List<VehiclePose> into)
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
            var (anchor, frontWay) = At(drawn.Path, railway, centre - def.FrontTruck * facing);
            var (rearAt, rearWay) = At(drawn.Path, railway, centre - def.RearTruck * facing);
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

            var spin = (car.Rolled - drawn.Spin) * facing / Math.Max(def.WheelDiameter * 0.5, 0.1);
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
    private static ((double X, double Y, double Z) At, Vector3 Way) At(TrackPath path, Railway railway, double fromFront)
    {
        var (leg, along) = path.At(fromFront);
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

/// Where a train was at one of the host's steps, as a snapshot gave it (Train.Heard): its path, how far its front had gone
/// (Train.Odometer), and each coupling's stretch.
public sealed record Heard(int At, TrackPath Path, double Odometer, double[] Extension);
