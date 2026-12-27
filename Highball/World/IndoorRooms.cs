using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace Highball.World;

/// The buildings' rooms nearest the camera, as shadows.glsl has them: the sun gets into a room only by its ways (sunReachesIn). A room's a
/// box with a roof that falls either way from where it's highest; its ways are its open doors, and what of its shut ones is outside their
/// sheet. Marked in the models (Tools/Buildings/rooms.py).
[StructLayout(LayoutKind.Sequential)]
public struct IndoorRooms
{
    /// The most rooms and ways sent (shadows.glsl's), and how far from the camera a building's looked at for them (metres).
    private const int Most = 8, MostWays = 96;
    public const double Reach = 1500.0;

    /// How far past a way's edges it still counts (metres): the shadow map draws the edge itself.
    private const float Edge = 0.15f;

    /// How far in from its side an open way's for (all the way), out of doors and on into the next room (roomWays' w).
    private const float Out = 1e9f, On = 2e9f;

    /// A room in its building's axes: its middle, at its roof's underside where that's highest; half its size across and along, and how far
    /// down it goes; how much its roof falls a metre, where along the fall it's highest (from the middle), and whether it falls along it
    /// (else across); and the ways in each of its sides (across - and +, along - and +): from where to where along the side (from the
    /// middle), its top (from the middle's height), and how far in from the side it's for.
    public sealed record Room(float3 Middle, float3 Half, float Fall, float Ridge, bool FallsAlong, float4[][] Ways)
    {
        /// Which way across it is, in the building's axes (TurnOf): what else is here is in its own.
        public float2 Turn { get; init; } = new(1f, 0f);

        /// The light in it (none: it's lit by the sky, as out of doors).
        public IndoorLight.Grid? Light { get; init; }
    }

    [InlineArray(Most)]
    private struct Each { private float4 _first; }

    [InlineArray(MostWays)]
    private struct EachWay { private float4 _first; }

    private float4 _count;
    private Each _places, _turns, _halves, _sides;
    private EachWay _ways;
    private Each _probes, _probeFirsts, _probeSteps;
    private float4 _lamps;

    /// The nearest rooms so far, nearest first (held here between frames, so nothing's made each).
    [ThreadStatic] private static List<(float Distance, Room Room, float3 At, float2 Across)>? _nearest;

    /// The mark a model has whose rooms aren't square to it: the way across them, one metre along it.
    public const string Turned = "turned";

    /// The way across a model's rooms, in its axes, from its marks: its own, but where they're turned.
    public static float2 TurnOf(Dictionary<string, float3> at)
    {
        if (!at.TryGetValue(Turned, out var t))
            return new float2(1f, 0f);
        var long_ = MathF.Sqrt(t.X * t.X + t.Z * t.Z);
        return new float2(t.X / long_, t.Z / long_);
    }

    /// A place in a model's axes, in its rooms'.
    public static float3 InRoom(float3 p, float2 turn) => new(p.X * turn.X + p.Z * turn.Y, p.Y, p.Z * turn.X - p.X * turn.Y);

    /// The way across the rooms of a building whose own across is this way.
    public static float2 AcrossOf(float2 across, float2 turn) => new(across.X * turn.X - across.Y * turn.Y, across.Y * turn.X + across.X * turn.Y);

    /// The rooms marked in a model.
    public static List<Room> Read(string path)
    {
        var at = new Dictionary<string, float3>();
        ModelFile.ReadNodes(path, n => n.StartsWith("inside_", StringComparison.Ordinal) || n.StartsWith("way_", StringComparison.Ordinal) || n.StartsWith("shut_", StringComparison.Ordinal) || n == Turned, at);
        var turn = TurnOf(at);
        foreach (var name in at.Keys.ToList())
            at[name] = InRoom(at[name], turn);
        var ways = at.Keys.Where(k => !k.StartsWith("inside_", StringComparison.Ordinal) && k.EndsWith('a') && at.ContainsKey(k[..^1] + "b"))
            .Select(k => (Shut: k[0] == 's', A: at[k], B: at[k[..^1] + "b"])).ToList();
        var lights = IndoorLight.Read(path);
        var rooms = new List<Room>();
        for (var n = 1; at.TryGetValue($"inside_{n}a", out var a) && at.TryGetValue($"inside_{n}b", out var b) && at.TryGetValue($"inside_{n}c", out var top) && at.TryGetValue($"inside_{n}d", out var down); n++)
        {
            var middle = new float3((a.X + b.X) / 2f, top.Y, (a.Z + b.Z) / 2f);
            var half = new float3(MathF.Abs(a.X - b.X) / 2f, top.Y - Math.Min(a.Y, b.Y), MathF.Abs(a.Z - b.Z) / 2f);
            var falls = MathF.Abs(down.Z - top.Z) > MathF.Abs(down.X - top.X);
            var run = falls ? down.Z - top.Z : down.X - top.X;
            var sides = new List<float4>[4];
            for (var k = 0; k < 4; k++)
                sides[k] = [];
            foreach (var (shut, p, q) in ways)
            {
                var (one, two) = (p - middle, q - middle);
                Side(sides[0], sides[1], one.X, two.X, one.Z, two.Z, half.X, half.Z, Math.Max(one.Y, two.Y), shut);
                Side(sides[2], sides[3], one.Z, two.Z, one.X, two.X, half.Z, half.X, Math.Max(one.Y, two.Y), shut);
            }

            rooms.Add(new Room(middle, half, MathF.Abs(run) < 1e-3f ? 0f : (top.Y - down.Y) / MathF.Abs(run), falls ? top.Z - middle.Z : top.X - middle.X, falls, [.. sides.Select(s => s.ToArray())]) { Light = n <= lights.Count ? lights[n - 1] : null, Turn = turn });
        }

        foreach (var room in rooms)
            for (var k = 0; k < 4; k++)
                foreach (ref var way in room.Ways[k].AsSpan())
                {
                    // (Just past its middle, under its top.)
                    var (out_, by) = ((k % 2 == 0 ? -1f : 1f) * ((k < 2 ? room.Half.X : room.Half.Z) + 0.3f), (way.X + way.Y) / 2f);
                    var past = new float3(room.Middle.X + (k < 2 ? out_ : by), 0f, room.Middle.Z + (k < 2 ? by : out_));
                    if (way.W == Out && rooms.Any(r => r != room && MathF.Abs(past.X - r.Middle.X) < r.Half.X && MathF.Abs(past.Z - r.Middle.Z) < r.Half.Z))
                        way.W = On;
                }

        return rooms;
    }

    /// A way put in the side it goes through, if it does either: from u0 to u1 through it, from v0 to v1 along it.
    private static void Side(List<float4> less, List<float4> more, float u0, float u1, float v0, float v1, float half, float length, float top, bool shut)
    {
        (u0, u1) = (Math.Min(u0, u1), Math.Max(u0, u1));
        (v0, v1) = (Math.Min(v0, v1), Math.Max(v0, v1));
        // (Its end's in the side it runs up to: it's a way through only what it runs along.)
        if (MathF.Abs(v0 + v1) / 2f >= length || v1 - v0 < u1 - u0)
            return;
        if (u0 < -half && u1 > -half)
            less.Add(new float4(v0 - Edge, v1 + Edge, top + Edge, shut ? u1 + half : Out));
        if (u0 < half && u1 > half)
            more.Add(new float4(v0 - Edge, v1 + Edge, top + Edge, shut ? half - u0 : Out));
    }

    public void Clear()
    {
        (_nearest ??= []).Clear();
        _count = default;
    }

    /// A room of a building standing here (relative to the camera), its across this way: kept if it's among the nearest.
    public readonly void Add(Room room, float3 building, float2 across)
    {
        var (m, h, near) = (room.Middle, room.Half, _nearest!);
        across = AcrossOf(across, room.Turn);
        var at = building + new float3(across.X * m.X - across.Y * m.Z, m.Y, across.Y * m.X + across.X * m.Z);
        var x = MathF.Max(MathF.Abs(at.X * across.X + at.Z * across.Y) - h.X, 0f);
        var z = MathF.Max(MathF.Abs(at.Z * across.X - at.X * across.Y) - h.Z, 0f);
        var distance = x * x + z * z;
        if (near.Count == Most && distance >= near[^1].Distance)
            return;
        if (near.Count == Most)
            near.RemoveAt(Most - 1);
        var k = near.Count;
        while (k > 0 && near[k - 1].Distance > distance)
            k--;
        near.Insert(k, (distance, room, at, across));
    }

    /// Which of the rooms laid out a lamp's light can reach, a bit each: those its ball (relative to the camera) touches.
    public readonly int Reached(float3 centre, float radius)
    {
        var reached = 0;
        for (var n = 0; n < (int)_count.X; n++)
        {
            var (place, turn, half) = (_places[n], _turns[n], _halves[n]);
            var (dx, dy, dz) = (centre.X - place.X, centre.Y - place.Y, centre.Z - place.Z);
            var x = MathF.Max(MathF.Abs(dx * turn.X + dz * turn.Y) - half.X, 0f);
            var z = MathF.Max(MathF.Abs(dz * turn.X - dx * turn.Y) - half.Y, 0f);
            var y = MathF.Max(MathF.Max(dy, -dy - half.W), 0f);
            if (x * x + y * y + z * z < radius * radius)
                reached |= 1 << n;
        }

        return reached;
    }

    /// The nearest laid out as the shaders read them; the light in them copied up if it isn't yet, and lamps: how much of theirs the rooms'
    /// lamps have (LocalLights.Indoors).
    public void Finish(IndoorLight light, float lamps)
    {
        _lamps = new float4(lamps, 0f, 0f, 0f);
        var ways = 0;
        foreach (var (_, room, at, across) in _nearest!)
        {
            if (ways + room.Ways.Sum(w => w.Length) > MostWays)
                break;
            var n = (int)_count.X;
            _places[n] = new float4(at, room.Half.X * room.Half.X + room.Half.Z * room.Half.Z);
            _turns[n] = new float4(across.X, across.Y, room.Fall, room.Ridge);
            _halves[n] = new float4(room.Half.X, room.Half.Z, room.FallsAlong ? 1f : 0f, room.Half.Y);
            _probes[n] = default;
            if (room.Light is { } grid)
            {
                if (grid.At < 0)
                    light.Want(grid);
                else
                    _probes[n] = new float4(grid.Across, grid.Up, grid.Along, grid.At);
                var (first, wide) = (grid.First - room.Middle, grid.Last - grid.First);
                _probeFirsts[n] = new float4(first, 0f);
                _probeSteps[n] = new float4((grid.Across - 1) / wide.X, (grid.Up - 1) / wide.Y, (grid.Along - 1) / wide.Z, 0f);
            }

            Span<float> ends = stackalloc float[4];
            for (var k = 0; k < 4; k++)
            {
                foreach (var way in room.Ways[k])
                    _ways[ways++] = new float4(way.X, way.Y, way.Z + at.Y, way.W);
                ends[k] = ways;
            }

            _sides[n] = new float4(ends[0], ends[1], ends[2], ends[3]);
            _count.X = n + 1;
        }

        // (A circle round them all: what's out of it is looked no further at.)
        var (count, middle, radius) = ((int)_count.X, float2.Zero, 0f);
        for (var n = 0; n < count; n++)
            middle += new float2(_places[n].X, _places[n].Z) / count;
        for (var n = 0; n < count; n++)
            radius = MathF.Max(radius, MathF.Sqrt((_places[n].X - middle.X) * (_places[n].X - middle.X) + (_places[n].Z - middle.Y) * (_places[n].Z - middle.Y)) + MathF.Sqrt(_places[n].W));
        _count = new float4(count, middle.X, middle.Y, radius * radius);
    }
}
