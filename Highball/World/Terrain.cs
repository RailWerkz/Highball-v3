using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.App;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct TerrainVertex(float3 position, float3 normal)
{
    public float3 Position = position;
    public float3 Normal = normal;

    // (The ground's colour and textures come from the land cover's splats, per pixel: TerrainCover.)
    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12)];
}

/// The route's ground as a quadtree of patches over the global sample grid. Every patch is 64 x 64 quads; a patch at
/// level L spaces its vertices 2^L samples apart (1 m at level 0, 8 m at level 3, 256 m at level 8; a level 5 patch is a
/// tile), and patches nearer the camera than DetailFactor of their own vertex spacings split into four. Levels 0 to 2
/// are only over 1 m tiles and need their full heights, so they only appear once those have loaded; the rest read the
/// coarse copy every tile keeps (an 8 m tile's own heights), and over 8 m tiles nothing splits past level 3.
///
/// Neighbouring patches of different levels are stitched as in DeathFromAbove: along an edge facing a coarser patch,
/// the finer one keeps only the vertices the coarse one also has and fans the row of quads inside onto them, so both
/// sides of the seam are the same straight segments. Since every level's grid nests in the next, that works for any
/// difference in level, and the stitched index lists are shared by every patch with the same edge ratios.
///
/// Patches are built on BRUTAL's job system (a JobStream), nearest first: each batch is the nearest of what's wanted
/// when the last one finishes, so what's no longer wanted is never built. Ahead of a moving camera, the patches and full
/// heights it's heading into are asked for too, as far ahead as it'll be in LookAhead seconds.
public sealed class Terrain : IDisposable
{
    public const int Quads = 64;
    public const int MaxLevel = 8;
    private const int FullLevels = 3;
    private const int MinUploadsPerFrame = 4;
    private const double UploadBudgetMs = 3.0;
    private const double LookAhead = 2.5;
    private const double MaxLookAhead = 6000.0;
    /// Patches held before the least recently used start going, a few a frame: freeing a GPU buffer takes a fraction
    /// of a millisecond, so letting hundreds go at once stalls a frame.
    private const int MaxPatches = 1200;
    private const int EvictionsPerFrame = 8;

    private readonly record struct Key(int Level, int X, int Z);

    private sealed class Patch
    {
        public required Key Key { get; init; }
        public required float3 Origin { get; init; }
        public required Mesh Mesh { get; init; }
        /// The middle of its vertices, relative to Origin, and the distance from there to the furthest.
        public required float3 Centre { get; init; }
        public required float Radius { get; init; }
        /// Vertices outside the built tiles, or null when every vertex is inside.
        public bool[]? Valid { get; init; }
        /// The quads split the other way, to lie along the slope; null when none are.
        public bool[]? Flips { get; init; }
        /// Its squares cut along retaining walls; null when none are.
        public TerrainCuts.Cuts? Cuts { get; init; }
        public Dictionary<int, (BufferEx Buffer, int Count)>? OwnIndices;
        public long Used;
    }

    /// Epoch: the terrain's version (Refresh) when the build started, so a refresh made while it ran still leaves the patch stale.
    private sealed record Built(Key Key, float3 Origin, TerrainVertex[] Vertices, bool[]? Valid, bool[]? Flips, TerrainCuts.Cuts? Cuts, int Epoch);

    private readonly TerrainSource _source;
    private readonly Dictionary<Key, Patch> _patches = [];
    /// Patches whose ground has been edited since they were built, with the edit count then: kept on screen until a
    /// rebuild started after that edit arrives.
    private readonly Dictionary<Key, int> _stale = [];
    /// Goes up with every edit and every tile loaded or let go (Refresh): what a patch's build started at, and its staleness, is
    /// told by.
    private int _version;
    /// The root patches over any built tile, and the source's version they're for.
    private HashSet<Key>? _roots;
    private int _rootsVersion = -1;
    private readonly ConcurrentQueue<Built> _built = new();
    private readonly Dictionary<int, (BufferEx Buffer, int Count)> _sharedIndices = [];
    private readonly HashSet<Key> _leaves = [];
    private readonly List<(Patch Patch, BufferEx Indices, int Count)> _drawList = [];

    /// The patches in view as they're drawn: how near each comes, which of _drawList it is, and its origin from the camera.
    private readonly List<(float Near, int Index, float3 Offset)> _inView = [];

    /// This frame's wanted patches, each with how soon it's needed (metres from the camera, plus a margin for the ones
    /// asked for early), and the ones being built (until what's built is taken in).
    private readonly Dictionary<Key, double> _requests = [];
    private readonly HashSet<Key> _inFlight = [];
    private readonly JobStream _jobs = new("Terrain", 0.6);
    private int _waiting;
    private bool _chosen;

    /// The patches wanted round the camera and not built yet (waiting or being built), as of the last Update.
    public int Building => _waiting + _inFlight.Count;

    /// Every patch wanted round the camera built (and patches chosen at least once).
    public bool Settled => _chosen && Building == 0;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private (double X, double Y, double Z, double Time)? _last;
    private (double X, double Y, double Z) _velocity;
    private (double X, double Y, double Z) _camera;
    private long _frame;

    /// How many vertex spacings away a patch must be before it's drawn that coarse; higher is finer.
    public float DetailFactor { get; set; } = 70f;

    /// How far off, in metres, ground stops being drawn or built. 0: no limit.
    public double ViewLimit { get; set; }

    /// Which way the camera faces across the ground (x, z), so tiles ahead are read before tiles behind.
    public (double X, double Z) Facing { get; set; } = (0.0, -1.0);

    public TerrainSource Source => _source;

    public Terrain(TerrainSource source) => _source = source;

    private float SpacingOf(int level) => _source.Spacing * (1 << level);

    /// How far round the camera the finest heights are streamed in (TerrainSource.Stream), and so how far off a tunnel's portal is drawn
    /// at the finest (Select).
    private double PortalReach => DetailFactor * SpacingOf(FullLevels) * 1.6;

    private static int SamplesOf(int level) => Quads << level;

    /// The patch's sample rectangle.
    private static (int X0, int Z0, int X1, int Z1) Rect(Key k)
    {
        var size = SamplesOf(k.Level);
        return (k.X * size, k.Z * size, (k.X + 1) * size, (k.Z + 1) * size);
    }

    // --- Choosing patches. ---

    /// Picks the patches to draw from the camera (world metres), asks for what's missing, and uploads what's built.
    public void Update(double cx, double cy, double cz)
    {
        _frame++;
        _camera = (cx, cy, cz);
        var (ax, ay, az) = Ahead(cx, cy, cz);
        _source.Stream(cx, cz, ax, az, Facing, ViewLimit > 0.0 ? ViewLimit : 20000.0, PortalReach);
        if (_source.TakeTileChanges() is { Count: > 0 } changes)
            Refresh(changes);

        var budget = Stopwatch.StartNew();
        for (var n = 0; (n < MinUploadsPerFrame || budget.Elapsed.TotalMilliseconds < UploadBudgetMs) && _built.TryDequeue(out var built); n++)
        {
            _inFlight.Remove(built.Key);
            if (built.Vertices is null)
                continue;
            if (_stale.TryGetValue(built.Key, out var edited) && edited <= built.Epoch)
                _stale.Remove(built.Key);
            if (_patches.Remove(built.Key, out var old))
                Release(old);

            var mesh = Mesh.Create<TerrainVertex>(built.Vertices, TerrainVertex.Layout, later: true, name: "terrain.mesh");
            var (centre, radius) = Bounds(built.Vertices);
            var patch = new Patch { Key = built.Key, Origin = built.Origin, Mesh = mesh, Centre = centre, Radius = radius, Valid = built.Valid, Flips = built.Flips, Cuts = built.Cuts, Used = _frame };
            _patches[built.Key] = patch;
        }

        _leaves.Clear();
        // (Only the roots over built tiles: a route of tens of thousands of tiles spread over a continent has most of its bounds empty.
        // Again whenever tiles have come or gone.)
        if (_rootsVersion != _source.Version)
            (_roots, _rootsVersion) = (null, _source.Version);
        _roots ??= Roots();

        // (Only the roots within the view's reach of the camera, or of where it's heading, are walked: not every one on the route.)
        var reach = (ViewLimit > 0.0 ? ViewLimit : 20000.0) + SamplesOf(MaxLevel) * _source.Spacing;
        foreach (var (px, pz, ahead) in (ReadOnlySpan<(double, double, bool)>)[(cx, cz, false), (ax, az, true)])
        {
            if (ahead && ax == cx && az == cz)
                continue;
            var size = SamplesOf(MaxLevel) * _source.Spacing;
            var (x0, x1) = ((int)Math.Floor((px - reach) / size), (int)Math.Floor((px + reach) / size));
            var (z0, z1) = ((int)Math.Floor((pz - reach) / size), (int)Math.Floor((pz + reach) / size));
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                    if (_roots.Contains(new Key(MaxLevel, x, z)))
                        Select(new Key(MaxLevel, x, z), px, ahead ? ay : cy, pz, ahead);
        }

        _waiting = _requests.Keys.Count(k => !_inFlight.Contains(k));
        _chosen = true;
        if (!_jobs.Busy && _waiting > 0)
        {
            var batch = _requests.Where(r => !_inFlight.Contains(r.Key)).OrderBy(r => r.Value).Take(_jobs.BatchSize).Select(r => r.Key).ToList();
            _inFlight.UnionWith(batch);
            var version = _version;
            _jobs.TryRun(batch.Select(k => ((Brutal.Concurrency.Jobs.IJob)new Job("terrain patch", () => BuildInto(k, version)), 1)));
        }

        _requests.Clear();

        _drawList.Clear();
        foreach (var key in _leaves)
            if (_patches.TryGetValue(key, out var patch) && Indices(patch) is { Count: > 0 } indices)
                _drawList.Add((patch, indices.Buffer, indices.Count));

        Evict();
    }

    /// Where the camera will be in LookAhead seconds at its recent speed, at most MaxLookAhead away. A jump (placing
    /// the camera, not flying it) starts the speed again from rest.
    private (double X, double Y, double Z) Ahead(double cx, double cy, double cz)
    {
        var now = _clock.Elapsed.TotalSeconds;
        if (_last is { } last && now > last.Time)
        {
            var dt = now - last.Time;
            var (vx, vy, vz) = ((cx - last.X) / dt, (cy - last.Y) / dt, (cz - last.Z) / dt);
            if (Math.Sqrt(vx * vx + vz * vz) * dt > 2000.0)
                _velocity = default;
            else
            {
                var t = Math.Min(1.0, dt * 4.0);
                _velocity = (_velocity.X + (vx - _velocity.X) * t, _velocity.Y + (vy - _velocity.Y) * t, _velocity.Z + (vz - _velocity.Z) * t);
            }
        }

        _last = (cx, cy, cz, now);
        var (ox, oy, oz) = (_velocity.X * LookAhead, _velocity.Y * LookAhead, _velocity.Z * LookAhead);
        var length = Math.Sqrt(ox * ox + oz * oz);
        if (length < 50.0)
            return (cx, cy, cz);
        var scale = Math.Min(1.0, MaxLookAhead / length);
        return (cx + ox * scale, cy + oy * scale, cz + oz * scale);
    }

    private double Distance(Key k, double cx, double cy, double cz)
    {
        var (x0, z0, x1, z1) = Rect(k);
        var (min, max) = _source.HeightRange(x0, z0, x1, z1);
        var s = _source.Spacing;
        var dx = Math.Max(0.0, Math.Max(x0 * s - cx, cx - x1 * s));
        var dy = Math.Max(0.0, Math.Max(min - cy, cy - max));
        var dz = Math.Max(0.0, Math.Max(z0 * s - cz, cz - z1 * s));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// Walks the quadtree from k for a camera at (cx, cy, cz). Ahead: for where the camera's heading, so it only asks
    /// for patches (and keeps the ones it would use) and draws nothing.
    private void Select(Key k, double cx, double cy, double cz, bool ahead)
    {
        var (x0, z0, x1, z1) = Rect(k);
        if (!_source.AnyBuilt(x0, z0, x1, z1))
            return;

        // Every patch the walk passes through is kept, not just the ones drawn: a parent is needed again the moment
        // its children are too far away to want.
        if (_patches.TryGetValue(k, out var patch))
            patch.Used = _frame;

        var distance = Distance(k, cx, cy, cz);
        if (ViewLimit > 0.0 && distance > ViewLimit)
            return;

        // A tunnel's portal, or a retaining wall, split down to the finest wherever the finest heights are in, so its mouth stays open and its wing walls
        // stand in the ground from afar.
        var portal = k.Level > 0 && distance < PortalReach && _source.AnyPortal(x0, z0, x1, z1, 1 << k.Level);
        var wantSplit = k.Level > 0 && (distance < DetailFactor * SpacingOf(k.Level) || portal) && (k.Level > FullLevels || _source.AnyFine(x0, z0, x1, z1));

        // Children are built a little before they're needed, so splitting rarely waits.
        if (k.Level > 0 && (distance < DetailFactor * SpacingOf(k.Level) * 1.5 || portal) && (k.Level > FullLevels || _source.AnyFine(x0, z0, x1, z1)))
            foreach (var child in Children(k))
                if (CanBuild(child))
                    Request(child, DetailFactor * SpacingOf(child.Level) * 0.5);

        if (wantSplit && (ahead || Children(k).All(c => !Covers(c) || (_patches.ContainsKey(c) && CanBuild(c)))))
        {
            foreach (var child in Children(k))
                if (!ahead || CanBuild(child))
                    Select(child, cx, cy, cz, ahead);
            return;
        }

        if (CanBuild(k))
            Request(k, ahead ? DetailFactor * SpacingOf(k.Level) * 0.5 : 0.0);

        if (ahead)
            return;
        _leaves.Add(k);
    }

    private bool Covers(Key k)
    {
        var (x0, z0, x1, z1) = Rect(k);
        return _source.AnyBuilt(x0, z0, x1, z1);
    }

    private static Key[] Children(Key k) =>
    [
        new(k.Level - 1, k.X * 2, k.Z * 2),
        new(k.Level - 1, k.X * 2 + 1, k.Z * 2),
        new(k.Level - 1, k.X * 2, k.Z * 2 + 1),
        new(k.Level - 1, k.X * 2 + 1, k.Z * 2 + 1),
    ];

    /// A patch can be built once every tile it reads that's wanted is in (normals reach one step past the edge), so it isn't built
    /// with holes about to fill; the fine levels once those tiles' full heights are too.
    private bool CanBuild(Key k)
    {
        var (x0, z0, x1, z1) = Rect(k);
        var step = 1 << k.Level;
        if (!_source.CoarseReady(x0 - step, z0 - step, x1 + step, z1 + step))
            return false;
        return k.Level >= FullLevels || _source.FullReady(x0 - step, z0 - step, x1 + step, z1 + step);
    }

    /// Asks for k to be built (or built again, if its ground was edited), as if it were margin metres further from the
    /// camera than it is.
    private void Request(Key k, double margin)
    {
        if (_patches.ContainsKey(k) && !_stale.ContainsKey(k))
            return;

        var priority = Distance(k, _camera.X, _camera.Y, _camera.Z) + margin;
        if (!_requests.TryGetValue(k, out var existing) || priority < existing)
            _requests[k] = priority;
    }

    /// A job: builds a patch, handing back an empty one if that fails so it's asked for again.
    private void BuildInto(Key key, int epoch)
    {
        try
        {
            _built.Enqueue(Build(key, epoch));
        }
        catch
        {
            _built.Enqueue(new Built(key, default, null!, null, null, null, epoch));
            throw;
        }
    }

    private void Evict()
    {
        if (_patches.Count <= MaxPatches)
            return;

        // (Far over, after a jump: a quarter of what's over each frame, so the old place's patches go in a few frames, not hundreds.)
        var over = _patches.Count - MaxPatches;
        var count = Math.Min(over, Math.Max(EvictionsPerFrame, over / 4));
        foreach (var patch in _patches.Values.Where(p => p.Used != _frame).OrderBy(p => p.Used).Take(count).ToList())
        {
            Release(patch);
            _patches.Remove(patch.Key);
        }
    }

    private static void Release(Patch patch)
    {
        patch.Mesh.Dispose();
        if (patch.OwnIndices is not null)
            foreach (var (buffer, _) in patch.OwnIndices.Values)
                Release(buffer);
    }

    /// Marks every patch touching any of the sample rectangles (and a step round them) to be built again, the ground not edited:
    /// tiles have been taken in or let go (TerrainSource.TakeTileChanges), so they're read from what's in now. Patches either side of
    /// a seam then read it alike. One pass over the patches, however many tiles changed.
    private void Refresh(List<(int X0, int Z0, int X1, int Z1)> changes)
    {
        var version = ++_version;
        var (cx0, cz0, cx1, cz1) = (changes.Min(c => c.X0), changes.Min(c => c.Z0), changes.Max(c => c.X1), changes.Max(c => c.Z1));
        foreach (var key in _patches.Keys)
        {
            var (px0, pz0, px1, pz1) = Rect(key);
            var step = 1 << key.Level;
            if (px1 + step < cx0 || px0 - step > cx1 || pz1 + step < cz0 || pz0 - step > cz1)
                continue;
            foreach (var (x0, z0, x1, z1) in changes)
                if (px1 + step >= x0 && px0 - step <= x1 && pz1 + step >= z0 && pz0 - step <= z1)
                {
                    _stale[key] = version;
                    break;
                }
        }
    }

    /// The root patches over any known tile, worked out again when the tiles known change.
    private HashSet<Key> Roots()
    {
        var rootSize = SamplesOf(MaxLevel);
        var roots = new HashSet<Key>();
        var quads = _source.Quads;
        foreach (var id in _source.Built)
        {
            var (x0, z0) = (id.I * quads, -(id.J + 1) * quads);
            for (var z = TerrainSource.FloorDiv(z0, rootSize); z <= TerrainSource.FloorDiv(z0 + quads - 1, rootSize); z++)
                for (var x = TerrainSource.FloorDiv(x0, rootSize); x <= TerrainSource.FloorDiv(x0 + quads - 1, rootSize); x++)
                    roots.Add(new Key(MaxLevel, x, z));
        }

        return roots;
    }

    // --- Building a patch (worker threads). ---

    private Built Build(Key k, int epoch)
    {
        var (x0, z0, _, _) = Rect(k);
        var step = 1 << k.Level;
        var spacing = SpacingOf(k.Level);
        var width = Quads + 1;
        var origin = new float3(x0 * _source.Spacing, 0f, z0 * _source.Spacing);
        var vertices = new TerrainVertex[width * width];
        bool[]? valid = null;
        // (In a coarser patch, the tunnels' mouths in it let down to their track, as the finest has them missing.)
        var mouths = k.Level == 0 ? [] : _source.MouthsNear(x0, z0, x0 + Quads * step, z0 + Quads * step, step);
        // (In the finest, the samples beside box tunnels' wing walls drawn against them, so the ground meets them.)
        var walls = k.Level == 0 ? _source.WallsNear(x0, z0, x0 + Quads, z0 + Quads) : [];
        // (And its squares cut along the retaining walls through it.)
        var retaining = k.Level == 0 ? _source.RetainingNear(x0, z0, x0 + Quads, z0 + Quads) : [];

        // (And opened along the roads' curbs.)
        var curbs = k.Level == 0 ? _source.CutsNear(x0, z0, x0 + Quads, z0 + Quads) : [];

        for (var z = 0; z < width; z++)
        {
            for (var x = 0; x < width; x++)
            {
                var gx = x0 + x * step;
                var gz = z0 + z * step;
                // (A tunnel's mouth only in the finest patches: further off, a coarser one's sample there would open a hole far wider.)
                if (!_source.TryHeight(gx, gz, out var h) || k.Level == 0 && _source.IsHole(gx, gz))
                {
                    valid ??= Enumerable.Repeat(true, width * width).ToArray();
                    valid[z * width + x] = false;
                    continue;
                }

                if (mouths.Length > 0)
                    h = _source.Opened(gx, gz, step, h, mouths);

                // Central differences one vertex spacing out, one-sided where the route ends.
                // (Not across a retaining wall: the ground's lit there as it lies on its own side of it.)
                bool Beside(int nx, int nz)
                {
                    foreach (var wall in retaining)
                        if (wall.Bounds is var b && gx >= b.X0 && gx <= b.X1 && gz >= b.Z0 && gz <= b.Z1 && wall.Crosses((gx, gz), (nx, nz)))
                            return false;
                    // (Nor in under a curb's pavement, dug out there.)
                    foreach (var cut in curbs)
                        if (cut.Bounds is var c && nx >= c.X0 && nx <= c.X1 && nz >= c.Z0 && nz <= c.Z1 && cut.Contains(nx, nz))
                            return false;
                    return true;
                }

                var hl = Beside(gx - step, gz) && _source.TryHeight(gx - step, gz, out var l) ? l : h;
                var hr = Beside(gx + step, gz) && _source.TryHeight(gx + step, gz, out var r) ? r : h;
                var hu = Beside(gx, gz - step) && _source.TryHeight(gx, gz - step, out var u) ? u : h;
                var hd = Beside(gx, gz + step) && _source.TryHeight(gx, gz + step, out var d) ? d : h;
                var normal = Normalize(new float3(hl - hr, 2f * spacing, hu - hd));

                var (dx, dz) = (0f, 0f);
                if (walls.Length > 0)
                {
                    (dx, dz, var top) = TerrainSource.ToWalls(gx, gz, walls);
                    (dx, dz, h) = (dx * _source.Spacing, dz * _source.Spacing, top ?? h);
                }

                vertices[z * width + x] = new TerrainVertex(new float3(x * spacing + dx, h, z * spacing + dz), normal);
            }
        }

        var cuts = retaining.Length > 0 ? TerrainCuts.Cut(vertices, valid, Quads, x0, z0, retaining) : null;
        cuts = GroundCuts.Open(vertices, valid, Quads, x0, z0, curbs, cuts);
        return new Built(k, origin, cuts?.Vertices ?? vertices, valid, Diagonals(vertices, spacing), cuts, epoch);
    }

    /// How much further one way across a quad has to climb than the other, per metre of vertex spacing, before the quad's
    /// split is turned to the gentler one.
    public const float FlipGain = 0.5f;

    /// Fewer quads than this needing it isn't worth the patch its own index list.
    public const int FewestFlips = 16;

    /// Which quads to split along their gentler diagonal. Split the same way everywhere, a steep slope running across the
    /// diagonals comes out as a sawtooth. Null when no quad needs it, so the patch can share the common index list.
    private static bool[]? Diagonals(TerrainVertex[] vertices, float spacing)
    {
        const int width = Quads + 1;
        bool[]? flips = null;
        var count = 0;
        for (var z = 0; z < Quads; z++)
            for (var x = 0; x < Quads; x++)
            {
                var (a, b, c, d) = (vertices[z * width + x].Position.Y, vertices[z * width + x + 1].Position.Y, vertices[(z + 1) * width + x].Position.Y, vertices[(z + 1) * width + x + 1].Position.Y);
                if (MathF.Abs(b - c) - MathF.Abs(a - d) <= FlipGain * spacing)
                    continue;
                flips ??= new bool[Quads * Quads];
                flips[z * Quads + x] = true;
                count++;
            }

        return count >= FewestFlips ? flips : null;
    }

    private static float3 Normalize(float3 v) => v / MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    // --- Stitched index lists. ---

    /// How many of this patch's quads one quad of the patch across each edge spans: 1 when it's as fine or finer
    /// (it does the stitching), 2^n when it's n levels coarser. Packed 3 bits an edge: north, south, west, east.
    private int Ratios(Key k)
    {
        var packed = 0;
        packed |= Log2Ratio(k, 0, -1) << 0;
        packed |= Log2Ratio(k, 0, 1) << 3;
        packed |= Log2Ratio(k, -1, 0) << 6;
        packed |= Log2Ratio(k, 1, 0) << 9;
        return packed;
    }

    private int Log2Ratio(Key k, int dx, int dz)
    {
        for (var level = k.Level; level <= MaxLevel; level++)
        {
            var shift = level - k.Level;
            if (_leaves.Contains(new Key(level, (k.X + dx) >> shift, (k.Z + dz) >> shift)))
                return Math.Min(shift, 6);
        }

        return 0;
    }

    /// The patch's index list for its neighbours this frame: shared by every whole patch with the same edge ratios, or
    /// its own when some of its vertices are off the route. Made when first needed and uploaded with the frame.
    private (BufferEx Buffer, int Count) Indices(Patch patch)
    {
        var ratios = Ratios(patch.Key);
        var cache = patch.Valid is null && patch.Flips is null && patch.Cuts is null ? _sharedIndices : patch.OwnIndices ??= [];
        if (cache.TryGetValue(ratios, out var indices))
            return indices;

        var list = Triangulate(ratios, patch.Valid, patch.Flips, patch.Cuts);
        indices = list.Length > 0 ? (Buffers.UploadLater(MemoryMarshal.AsBytes(list), VkBufferUsageFlags.IndexBufferBit, "terrain.indices"), list.Length) : (default, 0);
        cache[ratios] = indices;
        return indices;
    }

    /// Room for any stitching: the full grid, plus the fans along all four edges.
    private readonly uint[] _triangles = new uint[Quads * Quads * 6 + 4 * (Quads + 1) * 6];

    /// The triangles of a 64 x 64 grid with its edges stitched to the given ratios, skipping any that touch an invalid
    /// vertex, written into _triangles (main thread). Counter-clockwise seen from above.
    private ReadOnlySpan<uint> Triangulate(int ratios, bool[]? valid, bool[]? flips, TerrainCuts.Cuts? cuts)
    {
        const int width = Quads + 1;
        var indices = _triangles;
        var count = 0;
        var north = 1 << (ratios & 7);
        var south = 1 << ((ratios >> 3) & 7);
        var west = 1 << ((ratios >> 6) & 7);
        var east = 1 << ((ratios >> 9) & 7);

        uint At(int x, int z) => (uint)(z * width + x);

        // Seen from above (+Y), with x east and z south, counter-clockwise is a negative turn in x/z.
        void Triangle(int ax, int az, int bx, int bz, int cx, int cz)
        {
            var turn = (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
            if (turn == 0)
                return;
            if (valid is not null && (!valid[az * width + ax] || !valid[bz * width + bx] || !valid[cz * width + cx]))
                return;
            indices[count++] = At(ax, az);
            indices[count++] = turn < 0 ? At(bx, bz) : At(cx, cz);
            indices[count++] = turn < 0 ? At(cx, cz) : At(bx, bz);
        }

        var x0 = west > 1 ? 1 : 0;
        var x1 = east > 1 ? Quads - 1 : Quads;
        var z0 = north > 1 ? 1 : 0;
        var z1 = south > 1 ? Quads - 1 : Quads;

        for (var z = z0; z < z1; z++)
        {
            for (var x = x0; x < x1; x++)
            {
                if (cuts is not null && cuts.Squares[z * Quads + x])
                    continue;
                if (flips is not null && flips[z * Quads + x])
                {
                    Triangle(x, z, x, z + 1, x + 1, z + 1);
                    Triangle(x, z, x + 1, z + 1, x + 1, z);
                }
                else
                {
                    Triangle(x, z, x, z + 1, x + 1, z);
                    Triangle(x + 1, z, x, z + 1, x + 1, z + 1);
                }
            }
        }

        // DeathFromAbove's zip: walk the coarse vertices along the edge (every ratio-th one) and the grid row one in
        // together, advancing whichever side's next segment is centred first.
        void Stitch(int ratio, Func<int, int, (int X, int Z)> place, int innerFrom, int innerTo)
        {
            var edges = Quads / ratio + 1;
            var i = 0;
            var j = innerFrom;
            while (i < edges - 1 || j < innerTo)
            {
                var advanceEdge = j >= innerTo || (i < edges - 1 && ratio * i + ratio * (i + 1) <= j + j + 1);
                var (ex, ez) = place(ratio * i, 0);
                var (ix, iz) = place(j, 1);

                if (advanceEdge)
                {
                    var (nx, nz) = place(ratio * (i + 1), 0);
                    Triangle(ex, ez, ix, iz, nx, nz);
                    i++;
                }
                else
                {
                    var (nx, nz) = place(j + 1, 1);
                    Triangle(ex, ez, ix, iz, nx, nz);
                    j++;
                }
            }
        }

        if (north > 1) Stitch(north, (t, d) => (t, d), x0, x1);
        if (south > 1) Stitch(south, (t, d) => (t, Quads - d), x0, x1);
        if (west > 1) Stitch(west, (t, d) => (d, t), z0, z1);
        if (east > 1) Stitch(east, (t, d) => (Quads - d, t), z0, z1);

        if (cuts is null)
            return indices.AsSpan(0, count);
        // (The squares cut along retaining walls: their own triangles, but where a coarser patch's edge is stitched over them.)
        var whole = new List<uint>(count + cuts.Triangles.Length);
        whole.AddRange(indices.AsSpan(0, count));
        foreach (var (square, (from, length)) in cuts.Ranges)
            if (square % Quads >= x0 && square % Quads < x1 && square / Quads >= z0 && square / Quads < z1)
                whole.AddRange(cuts.Triangles.AsSpan(from, length));
        return whole.ToArray();
    }

    // --- Drawing. ---

    /// Draws the chosen patches in view. The pipeline is bound; push writes each patch's origin relative to the camera.
    /// How many patches were chosen to draw this frame.
    public int PatchesDrawn => _drawList.Count;

    /// The nearest first, so what a hill hides is passed over by the depth test, not shaded.
    public void Draw(CommandBuffer cmd, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        _inView.Clear();
        for (var k = 0; k < _drawList.Count; k++)
        {
            var patch = _drawList[k].Patch;
            var offset = new float3((float)(patch.Origin.X - cx), (float)-cy, (float)(patch.Origin.Z - cz));
            var middle = offset + patch.Centre;
            if (view.Sees(middle, patch.Radius + 2f))
                _inView.Add((MathF.Sqrt(middle.X * middle.X + middle.Y * middle.Y + middle.Z * middle.Z) - patch.Radius, k, offset));
        }

        _inView.Sort(static (a, b) => a.Near.CompareTo(b.Near));
        foreach (var (_, k, offset) in _inView)
        {
            var (patch, indices, count) = _drawList[k];
            push(offset);
            patch.Mesh.DrawWith(cmd, indices, count);
        }
    }

    /// Draws the patches that pass the test (a patch's middle relative to the camera, and its radius), for a shadow.
    /// What DrawCasters would draw for this test, as one number that changes whenever it would draw anything differently (a
    /// patch built again, a level of detail changed): shadows cached from the ground are drawn again when it changes.
    public int CasterSignature(double cx, double cy, double cz, Func<float3, float, bool> reaches)
    {
        var hash = new HashCode();
        foreach (var (patch, indices, count) in _drawList)
        {
            var offset = new float3((float)(patch.Origin.X - cx), (float)-cy, (float)(patch.Origin.Z - cz));
            if (!reaches(offset + patch.Centre, patch.Radius))
                continue;
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(patch.Mesh));
            hash.Add(indices.VkBuffer);
            hash.Add(count);
        }

        return hash.ToHashCode();
    }

    public void DrawCasters(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> reaches, Action<float3> push)
    {
        foreach (var (patch, indices, count) in _drawList)
        {
            var offset = new float3((float)(patch.Origin.X - cx), (float)-cy, (float)(patch.Origin.Z - cz));
            if (!reaches(offset + patch.Centre, patch.Radius))
                continue;

            push(offset);
            patch.Mesh.DrawWith(cmd, indices, count);
        }
    }

    private static (float3 Centre, float Radius) Bounds(TerrainVertex[] vertices)
    {
        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);
        foreach (var vertex in vertices)
        {
            min = float3.Min(min, vertex.Position);
            max = float3.Max(max, vertex.Position);
        }

        return ((min + max) * 0.5f, RailWerkz.Core.Utils.MathEx.Length(max - min) * 0.5f);
    }

    private static void Release(BufferEx buffer)
    {
        if (!buffer.IsNull())
            Gpu.Defer(buffer.Dispose);
    }

    public void Dispose()
    {
        _jobs.Dispose();

        foreach (var patch in _patches.Values)
        {
            patch.Mesh.Dispose();
            if (patch.OwnIndices is not null)
                foreach (var (buffer, _) in patch.OwnIndices.Values)
                    Release(buffer);
        }

        foreach (var (buffer, _) in _sharedIndices.Values)
            Release(buffer);

        _patches.Clear();
        _sharedIndices.Clear();
    }
}
