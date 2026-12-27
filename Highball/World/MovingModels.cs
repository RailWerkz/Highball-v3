using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// A part of a model that moves: its node's name, where it's hung in the model, and, a drawbridge's, where it is and how it's turned at
/// each key of its opening (from shut to open, each as far on as Keys says; none: it isn't in the animation).
public sealed record MovingPart(string Name, Vector3 Origin, float[] Keys, Vector3[]? Places, Quaternion[]? Turns)
{
    /// Where it is and how it's turned so far open (0 shut, 1 open), in the model's axes.
    public (Vector3 At, Quaternion Turn) PoseAt(double open)
    {
        if (Keys.Length == 0)
            return (Origin, Quaternion.Identity);
        var at = (float)Math.Clamp(open, 0.0, 1.0) * Keys[^1];
        var k = 1;
        while (k < Keys.Length - 1 && Keys[k] < at)
            k++;
        var f = Keys.Length < 2 ? 0f : Math.Clamp((at - Keys[k - 1]) / MathF.Max(Keys[k] - Keys[k - 1], 1e-6f), 0f, 1f);
        // (Slerp takes the short way from one key to the next, whichever sign they're written with.)
        return (Places is { } p ? Vector3.Lerp(p[k - 1], p[k], f) : Origin, Turns is { } t ? Quaternion.Normalize(Quaternion.Slerp(t[k - 1], t[k], f)) : Quaternion.Identity);
    }
}

/// A model that moves (Plans/MovingBridges.md): a drawbridge, which opens, or a turntable (Rim: how far its rim is from its middle; Floor:
/// how high its pit's floor is; RimTop: its rim's top; metres, in the model's axes).
public sealed record MovingModel(string Name, MovingPart[] Parts, double? Rim, double Floor, double RimTop)
{
    public bool Turntable => Rim is not null;

    /// How far past each of its tracks' ends its parts swing as it opens (metres, by the track's place in the building's: past its first
    /// end and its last), where a train would be struck. Worked out the first time it's asked.
    public (double Before, double After)[] Swings => _swings.Value;

    private readonly Lazy<(double Before, double After)[]> _swings = new(() => MovingModels.SwingsOf(Name, Parts));
}

/// The models that move, by name: read from the file's nodes named move_* (each a part, its meshes about its node's place), its animation
/// named open, and, a turntable's, its nodes turntable_rim and turntable_floor. Nothing drawn's read here, so a server has it too.
public static class MovingModels
{
    /// What a moving part's node's name starts with.
    public const string Prefix = "move_";

    private static readonly ConcurrentDictionary<string, Lazy<MovingModel?>> Known = new(StringComparer.OrdinalIgnoreCase);

    /// How near a track's middle (metres) and how high over its rails' tops (from, to) something in a train's way is.
    private const float WayHalf = 1.7f, WayFrom = 0.1f, WayTo = 5.0f;

    /// A model by its name, if it's one that moves.
    public static MovingModel? Of(string name) => Known.GetOrAdd(name, n => new Lazy<MovingModel?>(() => Read(n))).Value;

    /// What moves of an object, if anything does.
    public static MovingModel? Of(RouteObject? placed) => placed is { Kind: ObjectKind.Structure } ? Of(placed.Model) : null;

    private static MovingModel? Read(string name)
    {
        try
        {
            if (PlacedFiles.Find(name) is not { } path || !Moves(path))
                return null;
            var origins = new Dictionary<string, float3>();
            ModelFile.ReadNodes(path, n => n.StartsWith(Prefix, StringComparison.Ordinal) || n is "turntable_rim" or "turntable_floor", origins);
            var motion = ModelFile.ReadMotion(path, "open");
            static Vector3 Of(float3 p) => new(p.X, p.Y, p.Z);
            var parts = origins.Where(o => o.Key.StartsWith(Prefix, StringComparison.Ordinal))
                .Select(o => motion.TryGetValue(o.Key, out var m) ? new MovingPart(o.Key, Of(o.Value), m.Keys, m.Places, m.Turns) : new MovingPart(o.Key, Of(o.Value), [], null, null)).ToArray();
            if (parts.Length == 0)
                return null;
            if (!origins.TryGetValue("turntable_rim", out var rim))
                return new MovingModel(name, parts, null, 0.0, 0.0);
            return new MovingModel(name, parts, Math.Sqrt(rim.X * rim.X + rim.Z * rim.Z), origins.TryGetValue("turntable_floor", out var floor) ? floor.Y : 0.0, rim.Y);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Moving models: {name}: {e.Message}");
            return null;
        }
    }

    /// Whether a file's model moves, by its names alone: a building that doesn't (nearly every one) isn't read whole to know.
    private static bool Moves(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[20];
        file.ReadExactly(head);
        var json = new byte[BitConverter.ToInt32(head, 12)];
        file.ReadExactly(json);
        return json.AsSpan().IndexOf("\"move_"u8) >= 0;
    }

    internal static (double Before, double After)[] SwingsOf(string name, MovingPart[] parts)
    {
        var tracks = BuildingMeshes.ReadTracks(name);
        var swings = new (double Before, double After)[tracks.Count];
        if (PlacedFiles.Find(name) is not { } path || parts.All(p => p.Keys.Length == 0))
            return swings;
        var looks = ModelFile.ReadNodes(path, n => n.StartsWith(Prefix, StringComparison.Ordinal), []);
        foreach (var part in parts)
        {
            // (Its shape as points no further apart than Grain: its corners, and points over each of its bigger faces.)
            const float Grain = 0.3f;
            var points = new HashSet<(int, int, int)>();
            foreach (var (shape, _) in looks.GetValueOrDefault(part.Name) ?? [])
                for (var i = 0; i + 2 < shape.Indices.Length; i += 3)
                {
                    Vector3 Corner(int n) => shape.Positions[shape.Indices[i + n]] is var p ? new Vector3(p.X, p.Y, p.Z) : default;
                    var (a, b, c) = (Corner(0), Corner(1), Corner(2));
                    var n = Math.Clamp((int)MathF.Ceiling(MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a))) / Grain), 1, 200);
                    for (var u = 0; u <= n; u++)
                        for (var v = 0; u + v <= n; v++)
                        {
                            var q = (a + (b - a) * ((float)u / n) + (c - a) * ((float)v / n)) / (Grain * 0.5f);
                            points.Add(((int)MathF.Round(q.X), (int)MathF.Round(q.Y), (int)MathF.Round(q.Z)));
                        }
                }

            var found = points.Select(p => new Vector3(p.Item1, p.Item2, p.Item3) * (Grain * 0.5f)).ToArray();
            for (var k = 0; k <= 40; k++)
            {
                var (at, turn) = part.PoseAt(k / 40.0);
                foreach (var point in found)
                {
                    var p = Vector3.Transform(point, turn) + at;
                    var over = p.Y - (float)Crossings.RailTop;
                    if (over < WayFrom || over > WayTo)
                        continue;
                    for (var t = 0; t < tracks.Count; t++)
                        if (Math.Abs(p.X - tracks[t].X) < WayHalf)
                            swings[t] = (Math.Max(swings[t].Before, tracks[t].Z0 - p.Z), Math.Max(swings[t].After, p.Z - tracks[t].Z1));
                }
            }
        }

        return swings;
    }

    /// A building's turn, so its +z faces the way it's set to.
    public static Quaternion TurnOf(double heading)
    {
        var (sin, cos) = Math.SinCos(heading * Math.PI / 180.0);
        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)Math.Atan2(sin, -cos));
    }
}
