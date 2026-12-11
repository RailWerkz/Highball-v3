using System.Numerics;
using Brutal.Numerics;
using Highball.Sim;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The cars' brake hoses. A model's own (modelled hanging still at each end) are left out as it's read (OwnHoses), where each was fixed
/// kept; each car near the camera has one hung from each end in their place, strung along a curve in short straight bits (Hoses/,
/// Tools/Vehicles/air_hoses.py): parted, it hangs by its car; joined (VehiclePose.FrontHose, RearHose), it reaches for the middle
/// between its end and the other car's, sagging between, so the two meet wherever the slack and the curve put them. Joined or parted
/// while it's seen, it swings over.
public sealed partial class VehicleMeshes
{
    private static readonly string HoseModel = DeviceModel("Hoses/LOD0/hose.glb"), GladHandModel = DeviceModel("Hoses/LOD0/gladhand.glb");

    /// A model's empty nodes that say where its hoses are fixed, for one whose own can't be found (Tools/Vehicles/hose_places.py).
    private const string HoseFront = "Hose_Front", HoseRear = "Hose_Rear";

    /// How far from the camera hoses are drawn (metres), how near they're drawn in HoseBits bits rather than FarBits, how much each bit runs
    /// into the next, how long a glad hand is, and how long a hose takes to swing over (seconds).
    private const float HoseReach = 150f, HoseNear = 35f, BitsOverlap = 0.006f, GladHand = 0.09f, HoseSwing = 0.7f;
    private const int HoseBits = 8, FarBits = 4;

    /// Their bits' keys (past a device's): each end's, near and far.
    private const int HoseKeys = 910000;

    /// A bit of a hose to draw: where its foot is (the route's metres), how it's turned and how tall it's drawn, and its part's key.
    private readonly record struct HoseBit(List<Piece> Pieces, (double X, double Y, double Z) At, Quaternion Turn, float Tall, int Key);

    /// A hose's swing: how far over to its joined place it is (0 hanging to 1), and where that was last (its glad hand's face and the
    /// way it faced, in its car's own axes).
    private sealed class Swing
    {
        public float Over;
        public Vector3 Meet, Way;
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
            || KitOf(GladHandModel, _ => false, [], whole: true)?.Parts.GetValueOrDefault("Whole") is not { } hand)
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
                    Hang(pose, rear, from, away < HoseNear, bits ??= [], bit, hand, dt);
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
        if ((rear ? kit.HoseEnds.Rear : kit.HoseEnds.Front) is { } at)
            return Of(at);
        return rear ? new Vector3(-0.35f, 0.75f, 0.45f - pose.Length * 0.5f) : new Vector3(0.35f, 0.75f, pose.Length * 0.5f - 0.45f);
    }

    /// One hose, put as bits into those of its vehicle's.
    private void Hang(VehiclePose pose, bool rear, Vector3 from, bool near, List<HoseBit> bits, List<Piece> bit, List<Piece> hand, float dt)
    {
        var turn = pose.Body.Turn;
        var outward = rear ? -1f : 1f;
        // (Hanging: straight down by its end, a little in towards the coupler and out.)
        var hang = new Vector3(from.X * 0.4f, Math.Max(from.Y - 0.5f, 0.22f), from.Z + 0.16f * outward);
        var hangWay = Vector3.Normalize(new Vector3(-from.X * 0.3f, -1f, 0.35f * outward));

        // (Joined: the middle between the two ends, sagged below them, facing the other.)
        (Vector3 At, Vector3 Way)? joined = null;
        if ((rear ? pose.RearHose : pose.FrontHose) is var (other, otherRear) && _byKey.TryGetValue(other, out var next) && HoseAt(next, otherRear) is { } to)
        {
            var world = Vector3.Transform(to, next.Body.Turn) + new Vector3((float)(next.Body.At.X - pose.Body.At.X), (float)(next.Body.At.Y - pose.Body.At.Y),
                (float)(next.Body.At.Z - pose.Body.At.Z));
            var across = Vector3.Transform(world, Quaternion.Conjugate(turn));
            var middle = (from + across) * 0.5f;
            // (Hung as low as a hose that long hangs when its ends are that far off, never down to the ties.)
            var span = (across - from).Length() * 0.5f;
            var sag = MathF.Sqrt(Math.Max(0.66f * 0.66f - span * span, 0.04f));
            middle.Y = Math.Max(middle.Y - Math.Min(sag, 0.4f), 0.22f);
            var way = across - from;
            way.Y = 0f;
            joined = (middle, way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : new Vector3(0f, 0f, outward));
        }

        if (!_swings.TryGetValue((pose.Key, rear), out var swing))
            _swings[(pose.Key, rear)] = swing = new Swing { Over = joined is null ? 0f : 1f, Meet = hang, Way = hangWay };
        swing.Seen = _hoseFrame;
        if (joined is var (meet, facing))
            (swing.Meet, swing.Way) = (meet, facing);
        var step = dt / HoseSwing;
        swing.Over = Math.Clamp(swing.Over + (joined is null ? -step : step), 0f, 1f);
        var over = swing.Over * swing.Over * (3f - 2f * swing.Over);
        var face = Vector3.Lerp(hang, swing.Meet, over);
        var end = Vector3.Lerp(hangWay, swing.Way, over);
        end = end.LengthSquared() > 1e-6f ? Vector3.Normalize(end) : hangWay;

        var neck = face - end * GladHand;
        var (b, c) = (from + new Vector3(0f, -0.16f, 0.1f * outward), neck - end * 0.16f);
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
            var length = along.Length();
            if (length > 1e-4f)
                bits.Add(new HoseBit(bit, Place(last), turn * UpTo(along / length), length + BitsOverlap, key + k));
            last = p;
        }

        bits.Add(new HoseBit(hand, Place(neck), turn * UpTo(end), 1f, HoseKeys + (rear ? 149 : 49)));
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
    /// where an end had none; with none at all, where pieces of a material named for a hose are (its angle cocks), if it has any.
    public static (float3? Front, float3? Rear) OwnHoses(IList<ModelFile.Shape> shapes, IReadOnlyList<string> names, float3 origin)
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

            var tops = hoses.Select(h => Mean(h.Points.Where(p => p.Y > h.High.Y - 0.04f))).ToList();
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

        return (ends[0], ends[1]);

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
