using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A turnout end's moving parts, by its junction and which of its ends it is (a crossover has two), and its plan.
public readonly record struct SwitchPlan(int Junction, int End, TurnoutPlan Plan);

/// The turnouts' moving parts drawn (TurnoutMesh.Build's Points and Stand: the switch points, stretchers and throw rod, and the stand),
/// apart from their tiles' track, each a little mesh of its own about its points, with the track's pipeline. Each eases from one route
/// to the other over ThrowSeconds as its junction's thrown (Update, once a frame: the route each's set to now), a power switch's held
/// still LockSeconds either side of that, while its machine unlocks and locks them, and only one that's moving is built again. Drawn as far as the ties are. One junction's stands can be drawn into the outline's mask (DrawSilhouette: the
/// one the pointer's over, VehicleOutline).
public sealed class SwitchMeshes : IDisposable
{
    /// How long a turnout takes to go over from one route to the other, seconds.
    public const float ThrowSeconds = 3f;

    /// How long a power switch's machine takes to unlock its points before they move, and to lock them once they're over, seconds (by eye:
    /// no maker's figure found).
    public const float LockSeconds = 0.6f;

    /// How far a turnout's gone over a while on, set to a route (0 or 1): from 0 to 1 as its points move, a power switch's from as much
    /// below and to as much above as its lock takes (thrown back part way, it goes back through what it's done).
    public static float Gone(float gone, int set, float seconds, bool controlled) =>
        gone + Math.Clamp(Home(set, controlled) - gone, -seconds / ThrowSeconds, seconds / ThrowSeconds);

    /// How far that is once it's all the way over to a route, and locked.
    public static float Home(int set, bool controlled) => set + (controlled ? (set == 0 ? -LockSeconds : LockSeconds) / ThrowSeconds : 0f);

    /// How far over its points are drawn, so far gone (0 to 1, eased in and out).
    public static float Drawn(float gone) => Math.Clamp(gone, 0f, 1f) is var t ? t * t * (3f - 2f * t) : 0f;

    private sealed class Built(SwitchPlan plan, double x0, double z0, float gone)
    {
        public SwitchPlan Plan = plan;
        public readonly double X0 = x0, Z0 = z0;
        public float Gone = gone, BuiltAt = -1f;
        public Mesh? Points, Stand;
        public float Low, High;
    }

    private readonly Dictionary<(int Junction, int End), Built> _built = [];

    /// The painted stands' textures (TurnoutMesh.StandTexture: the hand throws', the machine's), while there's a turnout with one.
    private readonly KeptTextures<StandKind> _textures = new("Switch stand textures");

    /// The turnouts' ends to draw, in place of those before (each as far over as it was, a new one as its junction's set now); only
    /// those whose plans have changed (SamePlan) built again.
    public void Set(IEnumerable<SwitchPlan> plans, Func<int, int> setOf)
    {
        var wanted = plans.ToDictionary(p => (p.Junction, p.End));
        foreach (var key in _built.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            Free(_built[key]);
            _built.Remove(key);
        }

        foreach (var (key, plan) in wanted)
        {
            if (_built.TryGetValue(key, out var was))
            {
                if (SamePlan(was.Plan.Plan, plan.Plan))
                {
                    was.Plan = plan;
                    continue;
                }

                Free(was);
            }

            var points = plan.Plan.Normal[0].Part.From;
            _built[key] = new Built(plan, points.X, points.Z, was?.Gone ?? Home(setOf(plan.Junction), plan.Plan.Controlled));
        }
    }

    /// Whether two plans build the same turnout: its size, hands, stand, its crossover's spacing, and each route's track (each piece's
    /// shape, and its height at its ends and middle, as it's laid: what its points and stand are built on).
    private static bool SamePlan(TurnoutPlan a, TurnoutPlan b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if ((a.Number, a.Hand, a.Stand, a.Throws, a.Beside, a.Half, a.OtherTies, a.OtherBed) != (b.Number, b.Hand, b.Stand, b.Throws, b.Beside, b.Half, b.OtherTies, b.OtherBed))
            return false;
        static bool Same(List<Trackbed.Piece> x, List<Trackbed.Piece> y) =>
            x.Count == y.Count && x.Zip(y).All(p => p.First.Part == p.Second.Part
                && new[] { 0.0, 0.5, 1.0 }.All(t => Math.Abs(p.First.HeightAt(t) - p.Second.HeightAt(t)) < 1e-4));
        return Same(a.Normal, b.Normal) && Same(a.Reverse, b.Reverse);
    }

    /// Once a frame: each eased towards the route its junction's set to (so far in the seconds since the last), built again if it's
    /// moved.
    public void Update(float seconds, Func<int, int> setOf)
    {
        foreach (var b in _built.Values)
        {
            b.Gone = Gone(b.Gone, setOf(b.Plan.Junction), seconds, b.Plan.Plan.Controlled);
            if (b.BuiltAt != Drawn(b.Gone))
                Build(b);
        }
    }

    /// Once a frame: the stands' textures read in the background taken in (theirs drawn from then), and one no turnout's had for a while
    /// let go.
    public void TakeIn() => _textures.TakeIn(() => _built.Values.Select(b => b.Plan.Plan.Throws).Distinct().Select(TextureOf).OfType<KeptTexture>());

    private KeptTexture? TextureOf(StandKind kind) =>
        TurnoutMesh.StandTexture(kind) is { } path ? _textures.Of(kind, () => ModelMaps.Painted(path)) : null;

    /// Its points and stand built as far over as it's gone.
    private static void Build(Built b)
    {
        Free(b);
        var t = Drawn(b.Gone);
        var (low, high) = (float.MaxValue, float.MinValue);
        Mesh? Make(TurnoutParts parts)
        {
            var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
            TurnoutMesh.Build(b.Plan.Plan, b.X0, b.Z0, vertices, indices, [], [], 0f, parts, t);
            if (indices.Count == 0)
                return null;
            foreach (var v in vertices)
                (low, high) = (Math.Min(low, v.Position.Y), Math.Max(high, v.Position.Y));
            return Mesh.Create<TrackVertex>([.. vertices], TrackVertex.Layout, [.. indices], later: true, name: "track.switches");
        }

        (b.Points, b.Stand) = (Make(TurnoutParts.Points), Make(TurnoutParts.Stand));
        (b.Low, b.High, b.BuiltAt) = (low, high, t);
    }

    private static void Free(Built b)
    {
        b.Points?.Dispose();
        b.Stand?.Dispose();
        (b.Points, b.Stand) = (null, null);
    }

    /// Where each junction's stands are (the route's metres), for the pointer to pick.
    public IEnumerable<(int Junction, (double X, double Y, double Z) At)> Stands() =>
        _built.Values.Select(b => (b.Plan.Junction, TurnoutMesh.StandOf(b.Plan.Plan).At));

    private static float3 OffsetOf(Built b, Tile origin, double cx, double cy, double cz) =>
        new((float)(b.X0 - origin.I * Tiles.Size - cx), (float)-cy, (float)(b.Z0 + origin.J * Tiles.Size - cz));

    /// Draws those within the ties' reach and in view, with the track's pipeline bound; push writes each's origin relative to the camera.
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var b in _built.Values)
        {
            var offset = OffsetOf(b, origin, cx, cy, cz);
            var centre = offset + new float3(0f, (b.Low + b.High) * 0.5f, 0f);
            if (MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) > TrackMeshes.TieReach || !view.Sees(centre, 20f))
                continue;
            push(offset);
            b.Points?.Draw(cmd);
            if (TurnoutMesh.StandTexture(b.Plan.Plan.Throws) is null)
                b.Stand?.Draw(cmd);
        }
    }

    /// Draws the painted stands (TurnoutMesh.StandTexture) within the ties' reach and in view, with the models' pipeline bound (set 0
    /// each stand's texture); push writes each's origin relative to the camera.
    public void DrawStands(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var kind in (ReadOnlySpan<StandKind>)[StandKind.Low, StandKind.High, StandKind.Machine])
        {
            if (TurnoutMesh.StandTexture(kind) is null)
                continue;
            var bound = false;
            foreach (var b in _built.Values)
            {
                if (b.Plan.Plan.Throws != kind || b.Stand is not { } stand)
                    continue;
                var offset = OffsetOf(b, origin, cx, cy, cz);
                var centre = offset + new float3(0f, (b.Low + b.High) * 0.5f, 0f);
                if (MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) > TrackMeshes.TieReach || !view.Sees(centre, 20f))
                    continue;
                if (!bound)
                {
                    if (TextureOf(kind)?.Bind(cmd, layout) != true)
                        break;
                    bound = true;
                }

                push(offset);
                stand.Draw(cmd);
            }
        }
    }

    /// Draws one junction's stands into the outline's mask, with its pipeline bound (push each's origin from the camera, its height kept
    /// whole, unturned: VehicleOutline.Record). Where they are from the camera (none drawn, none).
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, int junction, Tile origin, double cx, double cy, double cz,
        Action<float4, System.Numerics.Quaternion> push)
    {
        (float3 Min, float3 Max)? bounds = null;
        foreach (var b in _built.Values)
        {
            if (b.Plan.Junction != junction || b.Stand is not { } stand)
                continue;
            push(new float4(OffsetOf(b, origin, cx, cy, cz), 1f), System.Numerics.Quaternion.Identity);
            stand.Draw(cmd);
            var (x, y, z) = TurnoutMesh.StandOf(b.Plan.Plan).At;
            var at = new float3((float)(x - origin.I * Tiles.Size - cx), (float)(y - cy), (float)(z + origin.J * Tiles.Size - cz));
            bounds = bounds is var (min, max) ? (float3.Min(min, at), float3.Max(max, at)) : (at, at);
        }

        return bounds;
    }

    public void Dispose()
    {
        foreach (var b in _built.Values)
            Free(b);
        _built.Clear();
        _textures.Dispose();
    }
}
