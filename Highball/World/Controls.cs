using System.Numerics;
using System.Text.Json;

namespace Highball.World;

/// A cab model's controls worked by hand (<model>.controls.json beside it: Tools/Vehicles/es44ah.py), each its own node in the model
/// (Control_<Name>, beside Body), about its pivot:
///   a lever: turned about its axis (the model's axes, through its node) from its first angle at its low value to its second at its
///   high, resting at its notches but where it's free (left as it's put); the sound its notch makes, where it has one (an FMOD event);
///   the nodes turned with it but not part of it (a slide over its slot: follows); and whether it's a pull lever (pulled to its high
///   while it's held, springing back to its low); a free stretch stepped through in so many detents (its Steps; none, smooth); and how
///   stiff it is to swing (Stiff: how much further the pointer goes than it does; 1, as far);
///   a push button: a pull lever slid along its axis rather than turned about it, its angles metres along it (kind push).
public sealed class Controls
{
    public sealed record Lever(string Node, string Name, Vector3 Axis, float[] Angles, float Low, float High, float[] Notches, string? Sound,
        (float From, float To, int Steps)[] Free, string[] Follows, bool Pull, bool Push, float Stiff = 1f);

    public required Lever[] Levers { get; init; }

    /// Whether a node's a control's (Control_<Name>).
    public static bool IsControl(string node) => node.StartsWith("Control_", StringComparison.Ordinal);

    /// A model's controls, if it has any (its .controls.json beside it; none, none).
    public static Controls? Of(string model)
    {
        var path = Path.ChangeExtension(model, ".controls.json");
        if (!File.Exists(path))
            return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        static float[] Floats(JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetSingle())];
        return new Controls
        {
            Levers = [.. document.RootElement.GetProperty("levers").EnumerateArray().Select(l =>
            {
                var axis = Floats(l.GetProperty("axis"));
                var limits = Floats(l.GetProperty("limits"));
                return new Lever(l.GetProperty("node").GetString()!, l.GetProperty("name").GetString()!, Vector3.Normalize(new Vector3(axis[0], axis[1], axis[2])),
                    Floats(l.GetProperty("angles")), limits[0], limits[1], Floats(l.GetProperty("notches")),
                    l.TryGetProperty("sound", out var sound) && sound.ValueKind == JsonValueKind.String ? sound.GetString() : null,
                    l.TryGetProperty("free", out var free) ? [.. free.EnumerateArray().Select(Floats).Select(r => (r[0], r[1], r.Length > 2 ? (int)r[2] : 0))] : [],
                    l.TryGetProperty("follows", out var follows) ? [.. follows.EnumerateArray().Select(f => f.GetString()!)] : [],
                    l.TryGetProperty("kind", out var kind) && kind.GetString() is "pull" or "push", kind.ValueKind == JsonValueKind.String && kind.GetString() == "push",
                    l.TryGetProperty("stiff", out var stiff) ? Math.Max(stiff.GetSingle(), 1f) : 1f);
            })],
        };
    }

    /// A lever's angle at a value (radians, about its axis).
    public static float AngleOf(Lever lever, float value) =>
        lever.Angles[0] + (Math.Clamp(value, lever.Low, lever.High) - lever.Low) / (lever.High - lever.Low) * (lever.Angles[1] - lever.Angles[0]);

    /// How a lever's turned at a value.
    public static Quaternion Turn(Lever lever, float value) => lever.Push ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(lever.Axis, AngleOf(lever, value));

    /// How far a lever's slid at a value (a push button's, along its axis; a lever turns, so none).
    public static Vector3 Slide(Lever lever, float value) => lever.Push ? lever.Axis * AngleOf(lever, value) : Vector3.Zero;

    /// How much a lever's value changes for a turn of a radian about its axis.
    public static float PerRadian(Lever lever) => (lever.High - lever.Low) / (lever.Angles[1] - lever.Angles[0]);

    /// How far round its axis a lever's turned from where it was grabbed to where a ray now meets the plane the grab turns in (radians,
    /// as its angles run; all in its body's axes, from its origin: pivot where it turns about); none where the ray runs along the plane
    /// or meets it behind.
    public static float? TurnedFrom(Lever lever, Vector3 pivot, Vector3 grab, Vector3 from, Vector3 way)
    {
        var axis = lever.Axis;
        var centre = pivot + axis * Vector3.Dot(grab - pivot, axis);
        var u = grab - centre;
        if (u.LengthSquared() < 1e-10f)
            return null;
        // (The pointer's ray met on the plane its grab turns in, or, where that's seen more edge-on than the plane square to the lever
        // (a toggle on a panel beside the seat, its plane nearly along the view), on that one, through its grab: either way, how far
        // round the axis it's got.)
        var across = Vector3.Normalize(u);
        var (plane, through) = MathF.Abs(Vector3.Dot(way, axis)) >= MathF.Abs(Vector3.Dot(way, across)) ? (axis, centre) : (across, grab);
        var facing = Vector3.Dot(way, plane);
        if (MathF.Abs(facing) < 1e-4f)
            return null;
        var along = Vector3.Dot(through - from, plane) / facing;
        if (along <= 0f)
            return null;
        var now = from + way * along - centre;
        now -= axis * Vector3.Dot(now, axis);
        if (u.LengthSquared() < 1e-10f || now.LengthSquared() < 1e-10f)
            return null;
        var w = Vector3.Cross(axis, u);
        return MathF.Atan2(Vector3.Dot(now, w) / w.Length(), Vector3.Dot(now, u) / u.Length());
    }

    /// Where a lever put at a value rests: there, where it's free (or it has no notches), at its detent nearest where its free stretch is
    /// stepped; else the notch nearest.
    public static float Nearest(Lever lever, float value)
    {
        if (lever.Notches.Length == 0)
            return Math.Clamp(value, lever.Low, lever.High);
        foreach (var (from, to, steps) in lever.Free)
            if (value >= from && value <= to)
                return steps > 0 ? from + MathF.Round((value - from) / (to - from) * steps) * (to - from) / steps : value;
        return lever.Notches.MinBy(n => MathF.Abs(n - value));
    }
}
