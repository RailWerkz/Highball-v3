using System.Numerics;
using System.Text.Json;

namespace Highball.World;

/// A locomotive model's parts that open (<model>.opens.json beside it: Tools/Vehicles/opens.py), each its own node (Open_<Name>, beside
/// Body) about its hinge or slide: a hinge turned about its axis (the model's axes, through its node) by Open radians, a slide moved
/// along it Open metres; the piece of it that's clicked and outlined (Grab, its own node posed with it; none, the whole part); the parts
/// that must be open before it opens (Needs: a mirror's sun visor over it), which open with it, first, and shut it, as they shut; and how
/// its grab turns about a spindle of its own as it opens (GrabTurn: a door's handle, turned down, then let back up as it swings).
public sealed class Opens
{
    public sealed record Part(string Node, string Name, Vector3 Axis, float Open, bool Slide, string? Grab, string[] Needs, Spindle? GrabTurn = null);

    /// A grab's spindle: where it is from its part's origin (the model's axes), its axis, and how far it's turned at most (radians).
    public sealed record Spindle(Vector3 At, Vector3 Axis, float Angle);

    public required Part[] Parts { get; init; }

    /// Whether a node's a part that opens (Open_<Name>, and its grab).
    public static bool IsOpen(string node) => node.StartsWith("Open_", StringComparison.Ordinal);

    /// A model's parts that open, if it has any (its .opens.json beside it; none, none).
    public static Opens? Of(string model)
    {
        var path = Path.ChangeExtension(model, ".opens.json");
        if (!File.Exists(path))
            return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        Part[] parts = [.. document.RootElement.GetProperty("opens").EnumerateArray().Select(p =>
            {
                var axis = p.GetProperty("axis").EnumerateArray().Select(v => v.GetSingle()).ToArray();
                return new Part(p.GetProperty("node").GetString()!, p.GetProperty("name").GetString()!, Vector3.Normalize(new Vector3(axis[0], axis[1], axis[2])),
                    p.GetProperty("open").GetSingle(), p.GetProperty("kind").GetString() == "slide",
                    p.TryGetProperty("grab", out var grab) ? grab.GetString() : null,
                    p.TryGetProperty("needs", out var needs) ? [.. needs.EnumerateArray().Select(n => n.GetString()!)] : [],
                    p.TryGetProperty("grabTurn", out var turn) ? new Spindle(Vector(turn.GetProperty("at")), Vector3.Normalize(Vector(turn.GetProperty("axis"))),
                        turn.GetProperty("angle").GetSingle()) : null);
            })];
        // (Only what this model has: one it hasn't would hold the part shut for good.)
        return new Opens { Parts = [.. parts.Select(p => p with { Needs = [.. p.Needs.Where(n => parts.Any(q => q.Name == n))] })] };
    }

    private static Vector3 Vector(JsonElement e)
    {
        var v = e.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        return new Vector3(v[0], v[1], v[2]);
    }

    /// A part wanted open or shut, as it's clicked: opened, what it needs open too; shut, what needs it shut too.
    public void Want(Dictionary<string, bool> wanted, string name, bool open)
    {
        wanted[name] = open;
        foreach (var part in Parts)
            if (open ? part.Name == name : part.Needs.Contains(name))
                foreach (var other in open ? part.Needs : [part.Name])
                    if (wanted.GetValueOrDefault(other) != open)
                        Want(wanted, other, open);
    }

    /// Whether a part may move towards where it's wanted yet: opening, once all it needs are fully open; shutting, once all that need it
    /// are fully shut (so a mirror never swings through its visor).
    public bool Free(string name, bool open, Dictionary<string, float> shown) => open
        ? Parts.FirstOrDefault(p => p.Name == name) is not { } part || part.Needs.All(n => shown.GetValueOrDefault(n) >= 1f)
        : Parts.All(p => !p.Needs.Contains(name) || shown.GetValueOrDefault(p.Name) <= 0f);

    /// How a part's turned, open so far (0 shut to 1 open: eased in and out).
    public static Quaternion Turn(Part part, float open) => part.Slide ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(part.Axis, part.Open * Eased(open));

    /// How far a part's slid, open so far.
    public static Vector3 Shift(Part part, float open) => part.Slide ? part.Axis * part.Open * Eased(open) : Vector3.Zero;

    /// How its grab's turned about its spindle, open so far (from its part's origin, in its part's axes): where the grab's origin goes
    /// and its turn. Turned down over the first GrabDown of the way, held, let back up by GrabBack (shut and open, at rest).
    public static (Vector3 Shift, Quaternion Turn) GrabPose(Part part, float open)
    {
        if (part.GrabTurn is not { } spindle)
            return (Vector3.Zero, Quaternion.Identity);
        var t = Math.Clamp(open, 0f, 1f);
        var held = Math.Min(t / GrabDown, 1f) * Math.Clamp((GrabBack - t) / (GrabBack - GrabHeld), 0f, 1f);
        var turn = Quaternion.CreateFromAxisAngle(spindle.Axis, spindle.Angle * Eased(held));
        return (spindle.At - Vector3.Transform(spindle.At, turn), turn);
    }

    private const float GrabDown = 0.12f, GrabHeld = 0.3f, GrabBack = 0.45f;

    private static float Eased(float open)
    {
        var t = Math.Clamp(open, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
