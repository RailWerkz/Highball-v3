using System.Runtime.CompilerServices;

namespace RailWerkz.Core.Utils;

public static class MathEx
{
    public const float Tau = MathF.PI * 2f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 Lerp(float3 a, float3 b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Saturate(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

    public static float SmoothStep(float edge0, float edge1, float value)
    {
        var t = Saturate((value - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    public static float Length(float3 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    public static float Length(float2 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y);
    public static float Distance(float3 a, float3 b) => Length(a - b);
    public static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static float3 Cross(float3 a, float3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public static float3 Normalize(float3 v)
    {
        var length = Length(v);
        return length > 1e-6f ? v / length : new float3(0f, 1f, 0f);
    }

    /// Direction from yaw (0 = +Z, turning towards +X) and pitch (up positive), as RailWerkz does.
    public static float3 Direction(float yaw, float pitch)
    {
        var cosPitch = MathF.Cos(pitch);
        return Normalize(new float3(MathF.Sin(yaw) * cosPitch, MathF.Sin(pitch), MathF.Cos(yaw) * cosPitch));
    }

    /// A repeatable pseudo-random 0-1 from a few integers (Lodestar's hash).
    public static float Hash(uint a, uint b = 0)
    {
        var h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        return (h & 0xFFFFFF) / (float)0xFFFFFF;
    }

    /// Vulkan perspective with reverse-Z and no far plane: depth is near / distance, 1 at the near plane falling to 0 at
    /// infinity, which spreads float depth evenly from a cab to the horizon. Clear depth to 0 and test GreaterOrEqual.
    /// Clip +Y is up (the viewport is flipped). Laid out like System.Numerics so it multiplies the same way (v * M).
    public static float4x4 Perspective(float fovYRadians, float aspect, float near)
    {
        var f = 1f / MathF.Tan(fovYRadians * 0.5f);
        var m = default(float4x4);
        m.M11 = f / aspect;
        m.M22 = f;
        m.M34 = -1f;
        m.M43 = near;
        return m;
    }

    /// LookAt from a direction. Prefer it when the direction is already known: eye + forward rounds the direction to
    /// the eye's float precision (~1e-4 at a km out), which a narrow field of view turns into pixels of jitter.
    public static float4x4 LookTo(float3 eye, float3 forward, float3 up)
    {
        var z = Normalize(-forward);
        var x = Normalize(Cross(up, z));
        var y = Cross(z, x);
        var m = float4x4.Identity;
        m.M11 = x.X; m.M21 = x.Y; m.M31 = x.Z;
        m.M12 = y.X; m.M22 = y.Y; m.M32 = y.Z;
        m.M13 = z.X; m.M23 = z.Y; m.M33 = z.Z;
        m.M41 = -Dot(x, eye);
        m.M42 = -Dot(y, eye);
        m.M43 = -Dot(z, eye);
        return m;
    }

    /// World point to clip space (x, y, z, w) through a view-projection.
    public static float4 Project(float3 p, in float4x4 m) =>
        new(p.X * m.M11 + p.Y * m.M21 + p.Z * m.M31 + m.M41,
            p.X * m.M12 + p.Y * m.M22 + p.Z * m.M32 + m.M42,
            p.X * m.M13 + p.Y * m.M23 + p.Z * m.M33 + m.M43,
            p.X * m.M14 + p.Y * m.M24 + p.Z * m.M34 + m.M44);
}

/// A small fast RNG (xorshift) with the helpers the game needs: ranges, disks, chance.
public sealed class Rng(uint seed = 0x1234567u)
{
    private uint _state = seed == 0 ? 0x1234567u : seed;

    public uint NextUInt()
    {
        var x = _state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _state = x;
        return x;
    }

    public float Next() => (NextUInt() & 0xFFFFFF) / (float)0x1000000;
    public float Range(float min, float max) => min + (max - min) * Next();
    public int Range(int min, int maxExclusive) => min + (int)(NextUInt() % (uint)Math.Max(1, maxExclusive - min));
    public float Sign() => Next() < 0.5f ? -1f : 1f;

    public T Pick<T>(IReadOnlyList<T> items) => items[Range(0, items.Count)];
}
