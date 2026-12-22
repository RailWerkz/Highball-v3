using System.Numerics;
using Brutal.Numerics;
using Highball.Sim;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The cars' brake hoses. A model's own (modelled hanging still at each end) are left out as it's read (OwnHoses), where each was fixed
/// kept; each car near the camera has one hung from each end in their place (Hoses/, Tools/Vehicles/glad_hand.py): its fitting at the
/// angle cock, the hose strung from it along a curve in short straight bits, and its glad hand on the end. Parted, the hand hangs by its
/// car, swinging as a pendulum once it's let go. Joined (VehiclePose.FrontHose, RearHose), the two hands meet face to face under the
/// middle between the two ends, gaskets together across the track, their shanks HandsLocked degrees apart in the track's line (each up
/// towards its own car) so each one's flange hooks behind the other's lug: the two hoses and hands one line, down from one car and up to
/// the other. Joining runs along one path (Over: 0 hanging to 1 locked): lifted to the
/// meeting place, held face to face HandsOffered apart, pushed together, twisted down to lock, let go with a sprung settle; parting runs
/// it back, then drops the hand to swing. Pulled apart (cars drawn past the hose's reach while it's joined), the hands snap free at once
/// and swing back, the hoses wobbling.
public sealed partial class VehicleMeshes
{
    private static readonly string HoseModel = DeviceModel("Hoses/LOD0/hose.glb"), GladHandModel = DeviceModel("Hoses/LOD0/gladhand.glb"),
        HoseCrimpModel = DeviceModel("Hoses/LOD0/hosecrimp.glb");

    /// A model's empty nodes that say where its hoses are fixed, for one whose own can't be found (Tools/Vehicles/hose_places.py).
    private const string HoseFront = "Hose_Front", HoseRear = "Hose_Rear";

    /// How far from the camera hoses are drawn (metres), how near they're drawn in HoseBits bits rather than FarBits, and how much each
    /// bit runs into the next.
    private const float HoseReach = 150f, HoseNear = 35f, BitsOverlap = 0.006f;

    /// How far along the hose each of its ends heads straight out (its fitting's way, its hand's shank) before it curves, as a share of
    /// how far apart they are.
    private const float HoseLead = 0.35f;
    private const int HoseBits = 8, FarBits = 4;

    /// The glad hand as modelled (glad_hand.py): from its gasket's face (its origin, looking +z) to where its hose goes in, up its shank
    /// (+y), and how far behind the face its shank's line runs.
    private const float HandReach = 0.150f, ShankBehind = -0.024f;

    /// Two hands' shanks apart (degrees), locked and as they're offered up (each one's lug clear of the other's flange); how far apart
    /// their faces are held before they're pushed together, and how far their gaskets are squeezed together once they are (metres).
    private const float HandsLocked = 120f, HandsOffered = 90f, HandsGap = 0.04f, HandsSqueezed = 0.001f;

    /// How long joining (or parting) takes (seconds), and where along it each step ends: lifted, pushed together, twisted to lock (the
    /// rest held, let go as it's passed).
    private const float JoinTime = 2.5f, Lifted = 0.45f, Pushed = 0.6f, Twisted = 0.8f;

    /// The joined pair's settle once let go (how fast it bounces, a second, how damped, how fast it's let drop); a hanging hand's swing
    /// (how damped, how fast it's let go as it's dropped, and furthest out, radians); a pulled-apart hose's wobble (metres, a second,
    /// how fast it dies).
    private const float SettleRate = 10f, SettleDamping = 0.6f, SettleDrop = 0.2f, SwingDamping = 0.12f, DropKick = 0.8f, SwingMost = 1.0f,
        WobbleSize = 0.06f, WobbleRate = 20f, WobbleDies = 4f, Gravity = 9.81f;

    /// How far down a model's own hose its way out of its fitting is taken from (metres below its top, from and to): past the fitting,
    /// before the hose has bent much.
    private const float OutletFrom = 0.06f, OutletTo = 0.14f;

    /// How far the top fitting's nipple and nut reach back up from where its hose starts (glad_hand.py's crimp), metres.
    private const float NippleIn = 0.064f;

    /// Joined, how far from its fitting to the middle a hose and its hand reach (metres: a locomotive's ends, far in behind the coupler,
    /// hang clear below it), and how far below its ends the pair hangs at most.
    private const float HoseHalf = 0.95f, SagMost = 0.55f;

    /// Pulled apart: how much further apart than they were when they locked its ends are, as the hoses are parted (metres).
    private const float PulledPast = 0.25f;

    /// Their bits' keys (past a device's): each end's, near and far.
    private const int HoseKeys = 910000;

    /// A bit of a hose to draw: where its foot is (the route's metres), how it's turned and how tall it's drawn, and its part's key.
    private readonly record struct HoseBit(List<Piece> Pieces, (double X, double Y, double Z) At, Quaternion Turn, float Tall, int Key);

    /// A hose's state: how far along joining it is (0 hanging to 1 locked), and which way it's going; where its hand last met the other
    /// (in its car's own axes: the middle, the way to the other, straight up), how far apart the two ends were then
    /// and as it locked; its settle (up, metres, and how fast), its swing (its hand out from straight below, radians across and along, and how
    /// fast) and how long since it was pulled apart (seconds; none, past the wobble).
    private sealed class Swing
    {
        public float Over;
        public bool Joining;
        public Vector3 Meet, Way, Up = Vector3.UnitY;
        public float Span, Locked = float.MaxValue;
        public float Settle, SettleSpeed;
        public Vector2 Out, OutSpeed;
        public float Pulled = float.MaxValue;
        public long Seen;
    }

    private readonly Dictionary<long, List<HoseBit>> _hoses = [];
    private readonly Dictionary<(long Vehicle, bool Rear), Swing> _swings = [];
    private readonly Dictionary<long, VehiclePose> _byKey = [];
    private long _hoseFrame;

    /// Once a frame (dt seconds on), the vehicles to draw set and their models made ready (Update): the hoses near the camera (the
    /// route's origin tile given) put where they are.
    public void HangHoses(Tile origin, double cx, double cz, float dt)
    {
        _hoses.Clear();
        _hoseFrame++;
        if (KitOf(HoseModel, _ => false, [], whole: true)?.Parts.GetValueOrDefault("Whole") is not { } bit
            || KitOf(GladHandModel, _ => false, [], whole: true)?.Parts.GetValueOrDefault("Whole") is not { } hand
            || KitOf(HoseCrimpModel, _ => false, [], whole: true)?.Parts.GetValueOrDefault("Whole") is not { } crimp)
            return;
        _byKey.Clear();
        foreach (var pose in _poses)
            _byKey[pose.Key] = pose;
        foreach (var pose in _poses)
        {
            if (pose.Length <= 0f)
                continue;
            var (x, z) = (pose.Body.At.X - origin.I * Tiles.Size - cx, pose.Body.At.Z + origin.J * Tiles.Size - cz);
            var away = Math.Max((float)Math.Sqrt(x * x + z * z) - pose.Length * 0.5f, 0f);
            if (away > HoseReach)
                continue;
            List<HoseBit>? bits = null;
            foreach (var rear in (ReadOnlySpan<bool>)[false, true])
                if (HoseAt(pose, rear) is { } from)
                    Hang(pose, rear, from, away < HoseNear, bits ??= [], bit, hand, crimp, dt);
            if (bits is not null)
                _hoses[pose.Key] = bits;
        }

        foreach (var (key, swing) in _swings)
            if (swing.Seen != _hoseFrame)
                _swings.Remove(key);
    }

    /// Where a vehicle's hose is fixed at one end (its body's own axes): its model's, or, one that had none, where most are. None while its
    /// model isn't made.
    private Vector3? HoseAt(VehiclePose pose, bool rear)
    {
        if (_waiting.Contains(pose.Key / TrainPoses.KeysPerTrain) || !_kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var kit) || kit is null)
            return null;
        // (Its fitting's nipple put where the model's own hose ended, up in its angle cock: the hose starting that much further on.)
        if ((rear ? kit.HoseEnds.Rear : kit.HoseEnds.Front) is { } at)
            return Of(at) + (HoseWayAt(pose, rear) is { } way ? way * NippleIn : Vector3.Zero);
        return rear ? new Vector3(-0.35f, 0.75f, 0.45f - pose.Length * 0.5f) : new Vector3(0.35f, 0.75f, pose.Length * 0.5f - 0.45f);
    }

    /// The way a vehicle's own hose ran out of its fitting at one end (its body's own axes), where its model had one.
    private Vector3? HoseWayAt(VehiclePose pose, bool rear) =>
        _kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var kit) && kit is not null && (rear ? kit.HoseWays.Rear : kit.HoseWays.Front) is { } way
            ? Of(way) : null;

    /// One hose, put as bits into those of its vehicle's.
    private void Hang(VehiclePose pose, bool rear, Vector3 from, bool near, List<HoseBit> bits, List<Piece> bit, List<Piece> hand, List<Piece> crimp, float dt)
    {
        var turn = pose.Body.Turn;
        var outward = rear ? -1f : 1f;

        // (Joined: the middle between the two ends, sagged below them; the way to the other, and up. Found
        // the same way round from both cars, by the world's up rather than either car's, so the two hands meet at the one place however
        // each car's rocking.)
        (Vector3 At, Vector3 Way, Vector3 Up, float Span)? joined = null;
        if ((rear ? pose.RearHose : pose.FrontHose) is var (other, otherRear) && _byKey.TryGetValue(other, out var next) && HoseAt(next, otherRear) is { } to)
        {
            var apartAt = new Vector3((float)(next.Body.At.X - pose.Body.At.X), (float)(next.Body.At.Y - pose.Body.At.Y), (float)(next.Body.At.Z - pose.Body.At.Z));
            var (mine, theirs) = (Vector3.Transform(from, turn), Vector3.Transform(to, next.Body.Turn) + apartAt);
            var middle = (mine + theirs) * 0.5f;
            // (Hung as low as a hose that long hangs when its ends are that far off, never down to the ties: their bodies' origins.)
            var span = (theirs - mine).Length() * 0.5f;
            var sag = MathF.Sqrt(Math.Max(HoseHalf * HoseHalf - span * span, 0.04f));
            middle.Y = Math.Max(middle.Y - Math.Min(sag, SagMost), apartAt.Y * 0.5f + 0.22f);
            var way = theirs - mine;
            way.Y = 0f;
            way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.Transform(new Vector3(0f, 0f, outward), turn);
            var own = Quaternion.Conjugate(turn);
            joined = (Vector3.Transform(middle, own), Vector3.Transform(way, own), Vector3.Transform(Vector3.UnitY, own), span * 2f);
        }

        if (!_swings.TryGetValue((pose.Key, rear), out var swing))
        {
            _swings[(pose.Key, rear)] = swing = new Swing { Over = joined is null ? 0f : 1f, Joining = joined is not null };
            if (joined is var (m0, w0, u0, span0))
                (swing.Meet, swing.Way, swing.Up, swing.Span, swing.Locked) = (m0, w0, u0, span0, span0);
        }

        swing.Seen = _hoseFrame;
        Step(swing, joined, from, dt);

        // (Hanging: straight down by its end, a little in towards the coupler and out, swung out as it's swinging.)
        var length = Math.Max(from.Y - 0.25f, 0.3f);
        var hangNeck = new Vector3(from.X * 0.4f, Math.Max(from.Y - 0.5f, 0.22f) + 0.09f, from.Z + 0.16f * outward);
        var swingOut = new Vector3(swing.Out.X, 0f, swing.Out.Y);
        var outAngle = Math.Min(swingOut.Length(), SwingMost);
        var neckHung = hangNeck + swingOut * length + new Vector3(0f, length * (1f - MathF.Cos(outAngle)), 0f);
        var shankHung = Vector3.Normalize(new Vector3(from.X * 0.3f, 1f, -0.35f * outward) - swingOut);
        var handHung = HandTurn(shankHung, new Vector3(0f, 0f, outward));

        // (Along the path: lifted to the meeting place, pushed together, twisted to lock; settled once it's let go.)
        var over = swing.Over;
        var gap = (HandsGap + HandsSqueezed) * (1f - Smooth((over - Lifted) / (Pushed - Lifted))) - HandsSqueezed;
        var apart = HandsOffered + (HandsLocked - HandsOffered) * Smooth((over - Pushed) / (Twisted - Pushed));
        // (Gaskets together across the track: each faces up the way to the other turned square across it (the two cars' ways opposite, so
        // their two facings are), its shank up and back towards its own car. Seen from its face, the other's shank is then `apart` round
        // from its own the way its lug and flange are made to lock.)
        var half = apart * 0.5f * MathF.PI / 180f;
        // (Never met (its way and up not known yet): no facing; it's only hanging.)
        var crossed = Vector3.Cross(swing.Up, swing.Way);
        var facing = crossed.LengthSquared() > 1e-8f ? Vector3.Normalize(crossed) : new Vector3(0f, 0f, outward);
        var shankMet = swing.Up * MathF.Cos(half) - swing.Way * MathF.Sin(half);
        var handMet = HandTurn(shankMet, facing);
        var faceMet = swing.Meet - facing * (gap * 0.5f) + swing.Up * swing.Settle;
        var neckMet = faceMet + Vector3.Transform(new Vector3(0f, HandReach, ShankBehind), handMet);
        Vector3 neck;
        Quaternion handTurn;
        if (over >= Lifted)
            (neck, handTurn) = (neckMet, handMet);
        else if (over <= 0f)
            (neck, handTurn) = (neckHung, handHung);
        else
        {
            var lift = Smooth(over / Lifted);
            neck = Vector3.Lerp(neckHung, neckMet, lift) + swing.Up * (0.08f * MathF.Sin(lift * MathF.PI));
            handTurn = Quaternion.Slerp(handHung, handMet, lift);
        }

        var face = neck - Vector3.Transform(new Vector3(0f, HandReach, ShankBehind), handTurn);
        var shank = Vector3.Transform(Vector3.UnitY, handTurn);

        // (The hose: down from its fitting, into its hand's ferrule along its shank, each end's lead a share of how far apart they are so
        // it never folds back on itself as the hand comes up near the fitting; wobbling a while once it's pulled apart.)
        var lead = Math.Clamp(Vector3.Distance(from, neck) * HoseLead, 0.03f, 0.16f);
        // (Out of its fitting the way the model's own hose went (its angle cock's outlet), or, where that isn't known, down and out.)
        var outlet = HoseWayAt(pose, rear) ?? Vector3.Normalize(new Vector3(0f, -1f, 0.6f * outward));
        var (b, c) = (from + outlet * lead, neck + shank * lead);
        if (swing.Pulled < 2f)
        {
            var wobble = WobbleSize * MathF.Exp(-WobbleDies * swing.Pulled) * MathF.Sin(WobbleRate * swing.Pulled);
            (b, c) = (b + new Vector3(wobble, 0f, -wobble * 0.5f * outward), c + new Vector3(-wobble * 0.7f, 0f, wobble * outward));
        }

        var at = pose.Body.At;
        (double, double, double) Place(Vector3 p)
        {
            var w = Vector3.Transform(p, turn);
            return (at.X + w.X, at.Y + w.Y, at.Z + w.Z);
        }

        var count = near ? HoseBits : FarBits;
        var key = HoseKeys + (rear ? 100 : 0) + (near ? 0 : 50);
        var last = from;
        for (var k = 1; k <= count; k++)
        {
            var t = k / (float)count;
            var u = 1f - t;
            var p = from * (u * u * u) + b * (3f * u * u * t) + c * (3f * u * t * t) + neck * (t * t * t);
            var along = p - last;
            var stretch = along.Length();
            if (stretch > 1e-4f)
                bits.Add(new HoseBit(bit, Place(last), turn * UpTo(along / stretch), stretch + BitsOverlap, key + k));
            last = p;
        }

        bits.Add(new HoseBit(crimp, Place(from), turn * UpTo(Vector3.Normalize(b - from)), 1f, HoseKeys + (rear ? 148 : 48)));
        bits.Add(new HoseBit(hand, Place(face), turn * handTurn, 1f, HoseKeys + (rear ? 149 : 49)));
    }

    /// A hose's state moved on dt seconds, joined (where) or not: along the joining path, its settle and swing as springs.
    private static void Step(Swing swing, (Vector3 At, Vector3 Way, Vector3 Up, float Span)? joined, Vector3 from, float dt)
    {
        if (joined is var (meet, way, up, span))
        {
            (swing.Meet, swing.Way, swing.Up, swing.Span, swing.Joining) = (meet, way, up, span, true);
            if (swing.Over >= 1f)
                swing.Locked = Math.Min(swing.Locked, span);
        }
        else if (swing.Joining)
        {
            swing.Joining = false;
            // (Parted with its ends drawn well past where they were as it locked: pulled apart, snapped free, swung back from the middle.)
            var hangUnder = new Vector3(from.X * 0.4f, 0f, from.Z);
            var met = new Vector3(swing.Meet.X, 0f, swing.Meet.Z);
            if (swing.Over >= Twisted && swing.Span > swing.Locked + PulledPast)
            {
                var length = Math.Max(from.Y - 0.25f, 0.3f);
                var toward = (met - hangUnder) / length;
                swing.Out = new Vector2(toward.X, toward.Z);
                if (swing.Out.Length() > SwingMost)
                    swing.Out = Vector2.Normalize(swing.Out) * SwingMost;
                (swing.OutSpeed, swing.Over, swing.Pulled) = (Vector2.Zero, 0f, 0f);
            }
        }

        var was = swing.Over;
        swing.Over = Math.Clamp(swing.Over + (swing.Joining ? dt : -dt) / JoinTime, 0f, 1f);
        // (Let go as it locks: dropped a little onto its hoses and settling. Dropped as it's parted: swinging on away from the middle.)
        if (was < Twisted && swing.Over >= Twisted)
            swing.SettleSpeed = -SettleDrop;
        if (was > 0f && swing.Over <= 0f && !swing.Joining)
        {
            var away = new Vector3(from.X * 0.4f, 0f, from.Z) - new Vector3(swing.Meet.X, 0f, swing.Meet.Z);
            if (away.LengthSquared() > 1e-6f)
                swing.OutSpeed += Vector2.Normalize(new Vector2(away.X, away.Z)) * DropKick;
        }

        if (swing.Over < 1f)
            swing.Locked = float.MaxValue;
        swing.Pulled = Math.Min(swing.Pulled + dt, float.MaxValue);

        // (The springs, in steps short enough to stay steady.)
        var pendulum = Gravity / Math.Max(from.Y - 0.25f, 0.3f);
        var steps = Math.Max((int)MathF.Ceiling(dt * 240f), 1);
        var h = dt / steps;
        for (var k = 0; k < steps; k++)
        {
            swing.SettleSpeed += (-SettleRate * SettleRate * swing.Settle - 2f * SettleDamping * SettleRate * swing.SettleSpeed) * h;
            swing.Settle += swing.SettleSpeed * h;
            swing.OutSpeed += (-pendulum * swing.Out - 2f * SwingDamping * MathF.Sqrt(pendulum) * swing.OutSpeed) * h;
            swing.Out += swing.OutSpeed * h;
        }
    }

    /// A glad hand's turn: its shank (+y) along a way, its face (+z) as near as it can be to another, square to it.
    private static Quaternion HandTurn(Vector3 shank, Vector3 facing)
    {
        var y = Vector3.Normalize(shank);
        var z = facing - y * Vector3.Dot(facing, y);
        z = z.LengthSquared() > 1e-6f ? Vector3.Normalize(z) : Vector3.Normalize(Vector3.Cross(Vector3.UnitX, y));
        var x = Vector3.Cross(y, z);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f)));
    }

    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// The turn that puts a model's up (+y) along a way (by way of straight down, which hoses mostly go, so it doesn't spin as one
    /// passes through it).
    private static Quaternion UpTo(Vector3 way)
    {
        var down = -Vector3.UnitY;
        var dot = Vector3.Dot(down, way);
        var turn = dot < -0.9999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI)
            : Quaternion.Normalize(new Quaternion(Vector3.Cross(down, way), 1f + dot));
        return turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
    }

    /// A model's own hoses taken out of its body's shapes (about its body's origin, so far from the model's): the separate pieces of
    /// them, whatever their material, at each end that hang as a hose does (from under a metre up down to its glad hand, on the side
    /// hoses are, in by the coupler), with the glad hands' own pieces by their feet. Gives where each was fixed (the top of it); none
    /// where an end had none; with none at all, where pieces of a material named for a hose are (its angle cocks), if it has any. And the
    /// way each end's ran down out of its fitting (its angle cock's outlet: from the top of it to a little way down it), where it had one.
    public static (float3? Front, float3? Rear, float3? FrontWay, float3? RearWay) OwnHoses(IList<ModelFile.Shape> shapes, IReadOnlyList<string> names, float3 origin)
    {
        var far = 0f;
        foreach (var shape in shapes)
            foreach (var index in shape.Indices)
                far = Math.Max(far, MathF.Abs(shape.Positions[index].Z + origin.Z));
        var found = new List<(int Shape, List<int> Triangles, Vector3 Low, Vector3 High, List<Vector3> Points)>();
        for (var s = 0; s < shapes.Count; s++)
            found.AddRange(EndPieces(shapes[s], origin, far).Select(p => (s, p.Triangles, p.Low, p.High, p.Points)));

        var drop = new Dictionary<int, HashSet<int>>();
        void Drop(int shape, List<int> triangles)
        {
            if (!drop.TryGetValue(shape, out var gone))
                drop[shape] = gone = [];
            gone.UnionWith(triangles);
        }

        var ends = new float3?[2];
        var ways = new float3?[2];
        for (var e = 0; e < 2; e++)
        {
            var side = e == 0 ? 1f : -1f;
            var hoses = found.Where(p => p.Low.Z * side > 0f && p.High.Z * side > 0f && p.Low.Y is > 0.05f and < 0.45f && p.High.Y is > 0.5f and < 1.05f
                && p.Low.X > -0.75f && p.High.X < 0.75f && p.High.X - p.Low.X < 0.65f && p.High.Z - p.Low.Z < 0.8f
                && (p.Low.X * p.High.X > 0f ? Math.Min(MathF.Abs(p.Low.X), MathF.Abs(p.High.X)) : 0f) < 0.15f && (p.Low.X + p.High.X) * 0.5f * side > 0.03f).ToList();
            foreach (var hose in hoses)
            {
                Drop(hose.Shape, hose.Triangles);
                var foot = Mean(hose.Points.Where(p => p.Y < hose.Low.Y + 0.05f));
                foreach (var hand in found)
                    if (hand.High.Y < 0.55f && (hand.High - hand.Low).Length() < 0.35f && Vector3.Distance((hand.Low + hand.High) * 0.5f, foot) < 0.25f)
                        Drop(hand.Shape, hand.Triangles);
            }

            var ended = hoses.Select(h => EndOf(h.Points, h.High.Y)).ToList();
            var tops = ended.Select(f => f.End).ToList();
            var outs = ended.Where(f => f.Way is not null).Select(f => f.Way!.Value).ToList();
            if (outs.Count > 0)
            {
                var way = Vector3.Normalize(Mean(outs));
                ways[e] = new float3(way.X, way.Y, way.Z);
            }

            // (An angle cock's: the named material's pieces at this end, on this side.)
            if (tops.Count == 0)
                for (var s = 0; s < shapes.Count; s++)
                    if (names[s].Contains("hose", StringComparison.OrdinalIgnoreCase))
                    {
                        var points = shapes[s].Positions.Select(p => Of(p + origin)).Where(p => p.Z * side > far - 1.4f && p.X * side > 0.1f && MathF.Abs(p.X) < 0.75f
                            && p.Y is > 0.4f and < 1.05f).ToList();
                        if (points.Count > 0)
                            tops.Add(Mean(points));
                    }
            if (tops.Count > 0)
            {
                var top = Mean(tops);
                ends[e] = new float3(top.X, top.Y, top.Z) - origin;
            }
        }

        foreach (var (s, gone) in drop)
        {
            var (old, kept) = (shapes[s].Indices, new List<uint>());
            for (var t = 0; t * 3 < old.Length; t++)
                if (!gone.Contains(t))
                    kept.AddRange([old[t * 3], old[t * 3 + 1], old[t * 3 + 2]]);
            shapes[s] = shapes[s] with { Indices = [.. kept] };
        }

        return (ends[0], ends[1], ways[0], ways[1]);

        // (A hose's end at its fitting and the way it runs out of it: roughly, its top and the way down to its middle a little below; then
        // exactly, the middle of its very end across that way, and the way from there to its middle a little way on.)
        static (Vector3 End, Vector3? Way) EndOf(List<Vector3> points, float high)
        {
            var top = Mean(points.Where(p => p.Y > high - 0.04f));
            var below = points.Where(p => p.Y < high - OutletFrom && p.Y > high - OutletTo).ToList();
            if (below.Count == 0 || Vector3.Normalize(Mean(below) - top) is not { Y: < -0.3f } way)
                return (top, null);
            var first = points.Min(p => Vector3.Dot(p, way));
            var end = Mean(points.Where(p => Vector3.Dot(p, way) < first + 0.012f));
            var on = points.Where(p => Vector3.Dot(p, way) - first is > OutletFrom and < OutletTo).ToList();
            if (on.Count > 0 && Vector3.Normalize(Mean(on) - end) is { Y: < -0.3f } exact)
                way = exact;
            return (end, way);
        }

        static Vector3 Mean(IEnumerable<Vector3> points)
        {
            var (sum, count) = (Vector3.Zero, 0);
            foreach (var p in points)
                (sum, count) = (sum + p, count + 1);
            return sum / Math.Max(count, 1);
        }
    }

    /// The separate pieces of a shape (its triangles joined wherever their corners are in the same place) wholly down by either end's
    /// coupler: each its triangles, its box and its points.
    private static List<(List<int> Triangles, Vector3 Low, Vector3 High, List<Vector3> Points)> EndPieces(ModelFile.Shape shape, float3 origin, float far)
    {
        bool Inside(Vector3 p) => MathF.Abs(p.X) < 0.8f && p.Y < 1.1f && MathF.Abs(p.Z) > far - 1.9f;
        var points = shape.Positions;
        var ids = new Dictionary<(int, int, int), int>();
        var places = new List<Vector3>();
        var id = new int[points.Length];
        for (var k = 0; k < points.Length; k++)
        {
            var p = Of(points[k] + origin);
            if (!Inside(p))
            {
                id[k] = -1;
                continue;
            }

            var cell = ((int)MathF.Round(p.X * 5000f), (int)MathF.Round(p.Y * 5000f), (int)MathF.Round(p.Z * 5000f));
            if (!ids.TryGetValue(cell, out id[k]))
            {
                ids[cell] = id[k] = places.Count;
                places.Add(p);
            }
        }

        var parent = Enumerable.Range(0, places.Count + 1).ToArray();
        int Root(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }

        // (Anything joined to what's outside the ends is joined to the last, which isn't a piece.)
        var outside = places.Count;
        for (var t = 0; t + 2 < shape.Indices.Length; t += 3)
        {
            var a = Root(id[shape.Indices[t]] is >= 0 and var x ? x : outside);
            for (var c = 1; c < 3; c++)
                parent[Root(id[shape.Indices[t + c]] is >= 0 and var y ? y : outside)] = a = Root(a);
        }

        var pieces = new Dictionary<int, (List<int> Triangles, Vector3 Low, Vector3 High, List<Vector3> Points)>();
        for (var t = 0; t + 2 < shape.Indices.Length; t += 3)
        {
            if (id[shape.Indices[t]] < 0 || Root(id[shape.Indices[t]]) is var root && root == Root(outside))
                continue;
            if (!pieces.TryGetValue(root, out var piece))
                piece = ([], new Vector3(float.MaxValue), new Vector3(float.MinValue), []);
            piece.Triangles.Add(t / 3);
            for (var c = 0; c < 3; c++)
            {
                var p = places[id[shape.Indices[t + c]]];
                (piece.Low, piece.High) = (Vector3.Min(piece.Low, p), Vector3.Max(piece.High, p));
                piece.Points.Add(p);
            }

            pieces[root] = piece;
        }

        return [.. pieces.Values];
    }
}
