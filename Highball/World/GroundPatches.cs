using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct TerrainVertex(float3 position, float3 normal, float4 cover, float4 materials)
{
    public float3 Position = position;
    public float3 Normal = normal;
    /// Ground colour from the land cover (linear) and how much of it is tree canopy.
    public float4 Cover = cover;
    /// How much of each ground texture: grass, bare earth, water.
    public float4 Materials = materials;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 4, 24), new(3, 4, 40)];
}

/// The route's ground (GroundSource) as a quadtree of patches over the global sample grid. Every patch is 64 x 64 quads; a patch at
/// level L spaces its vertices 2^L samples apart (2 m at level 0, 512 m at level 8), and patches nearer the camera than DetailFactor
/// of their own vertex spacings split into four. Levels 0 to 2 need the tiles' full samples, so they only appear once those are in;
/// the rest read the coarse copy. The finest patches carry the finer ground round the bridge ends over holes cut for it (Inserts).
///
/// Neighbouring patches of different levels are stitched as in DeathFromAbove: along an edge facing a coarser patch, the finer one
/// keeps only the vertices the coarse one also has and fans the row of quads inside onto them, so both sides of the seam are the same
/// straight segments; the stitched index lists are shared by every patch with the same edge ratios. Patches are built on worker
/// threads, nearest first, and a patch whose ground changed keeps being drawn until its new one's in. From v2's Terrain.
public sealed class GroundPatches : IDisposable
{
    public const int Quads = 64;
    public const int MaxLevel = 8;
    private const int FullLevels = 3;
    private const int MaxBuilding = 6;
    private const double UploadBudgetMs = 3.0;
    private const int MaxPatches = 1200;
    private const int EvictionsPerFrame = 8;

    /// How far texture coordinates run before they wrap: a whole number of every ground and track texture's repeat (see the shaders'
    /// texOrigin), so the camera's place within it is exact however far out the route runs, and the wrap leaves no seam.
    public const double TexturePeriod = 6804.0;

    /// How much further one way across a quad has to climb than the other, per metre of vertex spacing, before the quad's split is
    /// turned to the gentler one; and fewer quads than FewestFlips needing it isn't worth the patch its own index list.
    public const float FlipGain = 0.5f;
    public const int FewestFlips = 16;

    private readonly record struct Key(int Level, int X, int Z);

    private sealed class Patch
    {
        public required Key Key { get; init; }
        public required float3 Origin { get; init; }
        public required Mesh Mesh { get; init; }
        public required float3 Centre { get; init; }
        public required float Radius { get; init; }
        public bool[]? Valid { get; init; }
        public bool[]? Flips { get; init; }
        public Dictionary<int, (BufferEx Buffer, int Count)>? OwnIndices;
        public Mesh? Insert;
        public long Used;
    }

    private sealed record Built(Key Key, float3 Origin, TerrainVertex[]? Vertices, bool[]? Valid, bool[]? Flips, int Version,
        TerrainVertex[]? InsertVertices = null, uint[]? InsertIndices = null);

    private readonly GroundSource _source;
    private readonly Dictionary<Key, Patch> _patches = [];
    private readonly Dictionary<Key, int> _stale = [];
    private int _version;
    private Key[]? _roots;
    private readonly ConcurrentQueue<Built> _built = new();
    private readonly Dictionary<int, (BufferEx Buffer, int Count)> _sharedIndices = [];
    private readonly Dictionary<Key, int> _leaves = [];
    private readonly List<(Patch Patch, BufferEx Indices, int Count)> _drawList = [];
    private readonly Dictionary<Key, double> _requests = [];
    private readonly HashSet<Key> _inFlight = [];
    private (double X, double Y, double Z) _camera;
    private long _frame;

    /// How many vertex spacings away a patch must be before it's drawn that coarse; higher is finer.
    public float DetailFactor { get; set; } = 70f;

    /// How far off, in metres, ground stops being drawn or built.
    public double ViewLimit { get; set; } = 12000.0;

    public GroundSource Source => _source;
    public int DrawnPatches => _drawList.Count;

    /// How far round the camera every tile's full samples are wanted (the finest levels' reach, and some).
    public double FullReach => DetailFactor * SpacingOf(FullLevels) * 1.6;

    public GroundPatches(GroundSource source) => _source = source;

    private float SpacingOf(int level) => _source.Spacing * (1 << level);

    private static int SamplesOf(int level) => Quads << level;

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
        // (Every tile's coarse copy: the coarsest patches reach far past the view.)
        _source.Want(cx, cz, double.MaxValue, FullReach);
        foreach (var (x0, z0, x1, z1) in _source.TakeChanges())
            Refresh(x0, z0, x1, z1);

        var budget = System.Diagnostics.Stopwatch.StartNew();
        while (budget.Elapsed.TotalMilliseconds < UploadBudgetMs && _built.TryDequeue(out var built))
        {
            _inFlight.Remove(built.Key);
            if (built.Vertices is null)
                continue;
            if (_stale.TryGetValue(built.Key, out var changed) && changed <= built.Version)
                _stale.Remove(built.Key);
            if (_patches.Remove(built.Key, out var old))
                Release(old);

            var mesh = Mesh.Create<TerrainVertex>(built.Vertices, TerrainVertex.Layout, later: true);
            var (centre, radius) = Bounds(built.Vertices);
            var patch = new Patch { Key = built.Key, Origin = built.Origin, Mesh = mesh, Centre = centre, Radius = radius, Valid = built.Valid, Flips = built.Flips, Used = _frame };
            if (built.InsertVertices is { Length: > 0 } insert && built.InsertIndices is { Length: > 0 } insertIndices)
                patch.Insert = Mesh.Create<TerrainVertex>(insert, TerrainVertex.Layout, insertIndices, later: true);
            _patches[built.Key] = patch;
        }

        _leaves.Clear();
        _roots ??= Roots();
        foreach (var root in _roots)
            Select(root, cx, cy, cz);

        if (_inFlight.Count < MaxBuilding)
            foreach (var key in _requests.Where(r => !_inFlight.Contains(r.Key)).OrderBy(r => r.Value).Take(MaxBuilding - _inFlight.Count).Select(r => r.Key).ToList())
            {
                _inFlight.Add(key);
                var version = _version;
                Task.Run(() => BuildInto(key, version));
            }

        _requests.Clear();

        _drawList.Clear();
        foreach (var key in _leaves.Keys)
            if (_patches.TryGetValue(key, out var patch) && Indices(patch) is { Count: > 0 } indices)
                _drawList.Add((patch, indices.Buffer, indices.Count));

        Evict();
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

    /// Walks the quadtree from k for a camera at (cx, cy, cz).
    private void Select(Key k, double cx, double cy, double cz)
    {
        var (x0, z0, x1, z1) = Rect(k);
        if (!_source.AnyBuilt(x0, z0, x1, z1))
            return;

        // Every patch the walk passes through is kept, not just the ones drawn: a parent is needed again the moment its children are
        // too far away to want.
        if (_patches.TryGetValue(k, out var patch))
            patch.Used = _frame;

        var distance = Distance(k, cx, cy, cz);
        if (distance > ViewLimit)
            return;

        var wantSplit = k.Level > 0 && distance < DetailFactor * SpacingOf(k.Level);

        // Children are built a little before they're needed, so splitting rarely waits.
        if (k.Level > 0 && distance < DetailFactor * SpacingOf(k.Level) * 1.5)
            foreach (var child in Children(k))
                if (CanBuild(child))
                    Request(child, DetailFactor * SpacingOf(child.Level) * 0.5);

        if (wantSplit && Children(k).All(c => !Covers(c) || (_patches.ContainsKey(c) && CanBuild(c))))
        {
            foreach (var child in Children(k))
                Select(child, cx, cy, cz);
            return;
        }

        if (CanBuild(k))
            Request(k, 0.0);
        _leaves[k] = k.Level;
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

    /// Coarse levels can be built once every tile they read has its coarse copy in; the fine ones once every tile they read (normals
    /// reach one step past the edge) has its full samples.
    private bool CanBuild(Key k)
    {
        var (x0, z0, x1, z1) = Rect(k);
        var step = 1 << k.Level;
        return k.Level >= FullLevels
            ? _source.CoarseReady(x0 - step, z0 - step, x1 + step, z1 + step)
            : _source.FullReady(x0 - step, z0 - step, x1 + step, z1 + step);
    }

    /// Asks for k to be built (or built again, if its ground changed), as if it were margin metres further from the camera than it is.
    private void Request(Key k, double margin)
    {
        if (_patches.ContainsKey(k) && !_stale.ContainsKey(k))
            return;

        var priority = Distance(k, _camera.X, _camera.Y, _camera.Z) + margin;
        if (!_requests.TryGetValue(k, out var existing) || priority < existing)
            _requests[k] = priority;
    }

    /// Builds a patch (a worker), handing back an empty one if that fails so it's asked for again.
    private void BuildInto(Key key, int version)
    {
        try
        {
            _built.Enqueue(Build(key, version));
        }
        catch (Exception e)
        {
            _built.Enqueue(new Built(key, default, null, null, null, version));
            RailWerkz.Core.Logging.Log.Warn($"Terrain patch {key}: {e.Message}");
        }
    }

    private void Evict()
    {
        if (_patches.Count <= MaxPatches)
            return;

        var count = Math.Min(EvictionsPerFrame, _patches.Count - MaxPatches);
        foreach (var patch in _patches.Values.Where(p => p.Used != _frame).OrderBy(p => p.Used).Take(count).ToList())
        {
            Release(patch);
            _patches.Remove(patch.Key);
        }
    }

    private static void Release(Patch patch)
    {
        patch.Mesh.Dispose();
        patch.Insert?.Dispose();
        if (patch.OwnIndices is not null)
            foreach (var (buffer, _) in patch.OwnIndices.Values)
                Release(buffer);
    }

    /// Marks every patch touching the sample rectangle (and a step round it, which its normals read) to be built again.
    private void Refresh(int x0, int z0, int x1, int z1)
    {
        var version = ++_version;
        foreach (var key in _patches.Keys)
        {
            var (px0, pz0, px1, pz1) = Rect(key);
            var step = 1 << key.Level;
            if (px1 + step >= x0 && px0 - step <= x1 && pz1 + step >= z0 && pz0 - step <= z1)
                _stale[key] = version;
        }
    }

    /// The root patches over any built tile.
    private Key[] Roots()
    {
        var rootSize = SamplesOf(MaxLevel);
        var roots = new HashSet<Key>();
        var quads = _source.Quads;
        foreach (var id in _source.Built)
        {
            var (x0, z0) = (id.I * quads, -(id.J + 1) * quads);
            for (var z = GroundSource.FloorDiv(z0, rootSize); z <= GroundSource.FloorDiv(z0 + quads - 1, rootSize); z++)
                for (var x = GroundSource.FloorDiv(x0, rootSize); x <= GroundSource.FloorDiv(x0 + quads - 1, rootSize); x++)
                    roots.Add(new Key(MaxLevel, x, z));
        }

        return [.. roots.OrderBy(k => k.Z).ThenBy(k => k.X)];
    }

    // --- Building a patch (worker threads). ---

    private Built Build(Key k, int version)
    {
        var (x0, z0, _, _) = Rect(k);
        var step = 1 << k.Level;
        var spacing = SpacingOf(k.Level);
        const int width = Quads + 1;
        var origin = new float3(x0 * _source.Spacing, 0f, z0 * _source.Spacing);
        var vertices = new TerrainVertex[width * width];
        bool[]? valid = null;

        for (var z = 0; z < width; z++)
            for (var x = 0; x < width; x++)
            {
                var gx = x0 + x * step;
                var gz = z0 + z * step;
                if (!_source.TryHeight(gx, gz, out var h))
                {
                    valid ??= Enumerable.Repeat(true, width * width).ToArray();
                    valid[z * width + x] = false;
                    continue;
                }

                // Central differences one vertex spacing out, one-sided where the route ends.
                var hl = _source.TryHeight(gx - step, gz, out var l) ? l : h;
                var hr = _source.TryHeight(gx + step, gz, out var r) ? r : h;
                var hu = _source.TryHeight(gx, gz - step, out var u) ? u : h;
                var hd = _source.TryHeight(gx, gz + step, out var d) ? d : h;
                var normal = Normalize(new float3(hl - hr, 2f * spacing, hu - hd));

                var (cover, materials) = _source.Ground(gx, gz, spacing);
                vertices[z * width + x] = new TerrainVertex(new float3(x * spacing, h, z * spacing), normal, cover, materials);
            }

        var (insertVertices, insertIndices) = k.Level == 0 ? Inserts(x0, z0, ref valid) : (null, null);
        return new Built(k, origin, vertices, valid, Diagonals(vertices, spacing), version, insertVertices, insertIndices);
    }

    /// How far in from a detail region's edge its insert eases from the tiles' ground to its own, metres.
    private const float InsertFeather = 2f;

    /// A finest patch's detail inserts: for each detail region over it, its samples inside the region's edge made holes (so every grid
    /// square in the region goes, and none outside it), and over those squares a grid Sub times finer, from the region's ground shaped
    /// at that spacing. At the region's edge it's the tiles' ground exactly (along each square's side, straight between its two
    /// samples, as the terrain draws it), easing to its own over InsertFeather, so the two meet without a seam.
    private (TerrainVertex[]? Vertices, uint[]? Indices) Inserts(int x0, int z0, ref bool[]? valid)
    {
        const int width = Quads + 1;
        const int cell = NetworkLines.CellQuads;
        List<TerrainVertex>? vertices = null;
        List<uint>? indices = null;
        var spacing = _source.Spacing;
        foreach (var region in _source.DetailRegions)
        {
            if (!region.Touches(x0, z0, x0 + Quads, z0 + Quads))
                continue;
            var sub = region.Sub;
            var fine = _source.DetailHeights(region, out var n);
            if (fine is null)
                continue;

            for (var gz = Math.Max(region.Gz0 + 1, z0); gz <= Math.Min(region.Gz1 - 1, z0 + Quads); gz++)
                for (var gx = Math.Max(region.Gx0 + 1, x0); gx <= Math.Min(region.Gx1 - 1, x0 + Quads); gx++)
                {
                    valid ??= Enumerable.Repeat(true, width * width).ToArray();
                    valid[(gz - z0) * width + gx - x0] = false;
                }

            // The cells round it: how much finer each is (0: the tiles' ground), for where it meets them. A cell in another patch counts
            // as the tiles' ground: that patch may be drawn coarser, without its inserts, so the two can only meet on the tiles' ground.
            const int perPatch = Quads / cell;
            var round = new int[3, 3];
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                {
                    var (cx, cz) = (region.Cx + i, region.Cz + j);
                    var samePatch = GroundSource.FloorDiv(cx, perPatch) == GroundSource.FloorDiv(region.Cx, perPatch) &&
                                    GroundSource.FloorDiv(cz, perPatch) == GroundSource.FloorDiv(region.Cz, perPatch);
                    round[i + 1, j + 1] = samePatch ? _source.DetailSubAt(cx, cz) : 0;
                }

            // A cell's own ground at a place in the tiles' grid, straight between its finer samples.
            float CellAt(NetworkLines.DetailRegion other, double gxf, double gzf)
            {
                var heights = other == region ? fine : _source.DetailHeights(other, out _);
                if (heights is null)
                    return 0f;
                var m = cell * other.Sub + 1;
                var (fu, fv) = ((gxf - other.Gx0) * other.Sub, (gzf - other.Gz0) * other.Sub);
                var (u, v) = (Math.Clamp((int)Math.Floor(fu), 0, m - 2), Math.Clamp((int)Math.Floor(fv), 0, m - 2));
                var (tu, tv) = ((float)Math.Clamp(fu - u, 0.0, 1.0), (float)Math.Clamp(fv - v, 0.0, 1.0));
                var top = heights[v * m + u] + (heights[v * m + u + 1] - heights[v * m + u]) * tu;
                var bottom = heights[(v + 1) * m + u] + (heights[(v + 1) * m + u + 1] - heights[(v + 1) * m + u]) * tu;
                return top + (bottom - top) * tv;
            }

            float Bilinear(double gxf, double gzf, Func<int, int, float> at)
            {
                var (gx, gz) = ((int)Math.Floor(gxf), (int)Math.Floor(gzf));
                var (fx, fz) = ((float)(gxf - gx), (float)(gzf - gz));
                var top = at(gx, gz) + (at(gx + 1, gz) - at(gx, gz)) * fx;
                var bottom = at(gx, gz + 1) + (at(gx + 1, gz + 1) - at(gx, gz + 1)) * fx;
                return top + (bottom - top) * fz;
            }

            // The ground drawn at a finer sample (u, v) of the cell. Where it meets the tiles' ground it's theirs exactly, easing to its
            // own over InsertFeather. On a side or corner it shares with a coarser cell, it's that one's.
            float Height(int u, int v)
            {
                u = Math.Clamp(u, 0, n - 1);
                v = Math.Clamp(v, 0, n - 1);
                var (gxf, gzf) = (region.Gx0 + u / (double)sub, region.Gz0 + v / (double)sub);
                var unit = spacing / sub;
                var (w0, e0, n0, s0) = (u * unit, (n - 1 - u) * unit, v * unit, (n - 1 - v) * unit);
                var edge = float.MaxValue;
                if (round[0, 1] == 0) edge = MathF.Min(edge, w0);
                if (round[2, 1] == 0) edge = MathF.Min(edge, e0);
                if (round[1, 0] == 0) edge = MathF.Min(edge, n0);
                if (round[1, 2] == 0) edge = MathF.Min(edge, s0);
                if (round[0, 0] == 0) edge = MathF.Min(edge, MathF.Sqrt(w0 * w0 + n0 * n0));
                if (round[2, 0] == 0) edge = MathF.Min(edge, MathF.Sqrt(e0 * e0 + n0 * n0));
                if (round[0, 2] == 0) edge = MathF.Min(edge, MathF.Sqrt(w0 * w0 + s0 * s0));
                if (round[2, 2] == 0) edge = MathF.Min(edge, MathF.Sqrt(e0 * e0 + s0 * s0));
                var w = Math.Clamp(edge / InsertFeather, 0f, 1f);
                var coarse = Bilinear(gxf, gzf, (a, b) => _source.TryHeight(a, b, out var h) ? h : 0f);
                if (w <= 0f)
                    return coarse;

                var owner = region;
                var (onW, onE, onN, onS) = (u == 0, u == n - 1, v == 0, v == n - 1);
                if (onW || onE || onN || onS)
                    for (var j = onN ? -1 : 0; j <= (onS ? 1 : 0); j++)
                        for (var i = onW ? -1 : 0; i <= (onE ? 1 : 0); i++)
                            if (round[i + 1, j + 1] is > 0 and var other && other < owner.Sub)
                                owner = new NetworkLines.DetailRegion(region.Cx + i, region.Cz + j, other);
                var own = (owner == region ? fine[v * n + u] : CellAt(owner, gxf, gzf)) + Bilinear(gxf, gzf, _source.EditAt);
                return coarse + (own - coarse) * w;
            }

            // The squares of the cell in this patch, in finer samples from the cell's corner.
            var (qx0, qz0) = (Math.Max(region.Gx0, x0), Math.Max(region.Gz0, z0));
            var (qx1, qz1) = (Math.Min(region.Gx1, x0 + Quads), Math.Min(region.Gz1, z0 + Quads));
            if (qx1 <= qx0 || qz1 <= qz0)
                continue;
            var (u0, v0, u1, v1) = ((qx0 - region.Gx0) * sub, (qz0 - region.Gz0) * sub, (qx1 - region.Gx0) * sub, (qz1 - region.Gz0) * sub);

            vertices ??= [];
            indices ??= [];
            var first = (uint)vertices.Count;
            var columns = u1 - u0 + 1;
            var fineSpacing = spacing / sub;
            var grounds = new Dictionary<(int, int), (float4 Cover, float4 Materials)>();
            (float4 Cover, float4 Materials) GroundAt(int gx, int gz)
            {
                if (!grounds.TryGetValue((gx, gz), out var g))
                    grounds[(gx, gz)] = g = _source.Ground(gx, gz, spacing);
                return g;
            }

            // (Each row's heights, and the rows either side, worked out once.)
            var row = new float[columns];
            var above = new float[columns];
            var below = new float[columns];
            for (var v = v0; v <= v1; v++)
            {
                for (var u = u0; u <= u1; u++)
                    (row[u - u0], above[u - u0], below[u - u0]) = (Height(u, v), Height(u, v - 1), Height(u, v + 1));

                for (var u = u0; u <= u1; u++)
                {
                    var h = row[u - u0];
                    var left = u > u0 ? row[u - u0 - 1] : Height(u - 1, v);
                    var right = u < u1 ? row[u - u0 + 1] : Height(u + 1, v);
                    var normal = Normalize(new float3(left - right, 2f * fineSpacing, above[u - u0] - below[u - u0]));
                    var (gx, tx) = Math.DivRem(u, sub);
                    var (gz, tz) = Math.DivRem(v, sub);
                    var (fx, fz) = (tx / (float)sub, tz / (float)sub);
                    var (x, z) = (region.Gx0 + gx, region.Gz0 + gz);
                    var (a, b, c, d) = (GroundAt(x, z), GroundAt(x + 1, z), GroundAt(x, z + 1), GroundAt(x + 1, z + 1));
                    var (wa, wb, wc, wd) = ((1f - fx) * (1f - fz), fx * (1f - fz), (1f - fx) * fz, fx * fz);
                    var position = new float3((x - x0 + fx) * spacing, h, (z - z0 + fz) * spacing);
                    vertices.Add(new TerrainVertex(position, normal,
                        a.Cover * wa + b.Cover * wb + c.Cover * wc + d.Cover * wd,
                        a.Materials * wa + b.Materials * wb + c.Materials * wc + d.Materials * wd));
                }
            }

            // Counter-clockwise seen from above, as Triangulate's.
            for (var v = 0; v < v1 - v0; v++)
                for (var u = 0; u < u1 - u0; u++)
                {
                    var i = first + (uint)(v * columns + u);
                    var (right, down) = (i + 1, i + (uint)columns);
                    indices.AddRange([i, down, right, right, down, down + 1]);
                }
        }

        return (vertices?.ToArray(), indices?.ToArray());
    }

    /// Which quads to split along their gentler diagonal. Split the same way everywhere, a steep slope running across the
    /// diagonals comes out as a sawtooth. Null when too few quads need it, so the patch can share the common index list.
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

    /// How many of this patch's quads one quad of the patch across each edge spans: 1 when it's as fine or finer (it does the
    /// stitching), 2^n when it's n levels coarser. Packed 3 bits an edge: north, south, west, east.
    private int Ratios(Key k) => Log2Ratio(k, 0, -1) | Log2Ratio(k, 0, 1) << 3 | Log2Ratio(k, -1, 0) << 6 | Log2Ratio(k, 1, 0) << 9;

    private int Log2Ratio(Key k, int dx, int dz)
    {
        for (var level = k.Level; level <= MaxLevel; level++)
        {
            var shift = level - k.Level;
            if (_leaves.ContainsKey(new Key(level, (k.X + dx) >> shift, (k.Z + dz) >> shift)))
                return Math.Min(shift, 6);
        }

        return 0;
    }

    /// The patch's index list for its neighbours this frame: shared by every whole patch with the same edge ratios, or its own when
    /// some of its vertices are off the route or its quads are split the other way. Made when first needed.
    private (BufferEx Buffer, int Count) Indices(Patch patch)
    {
        var ratios = Ratios(patch.Key);
        var cache = patch.Valid is null && patch.Flips is null ? _sharedIndices : patch.OwnIndices ??= [];
        if (cache.TryGetValue(ratios, out var indices))
            return indices;

        var list = Triangulate(ratios, patch.Valid, patch.Flips);
        indices = list.Length > 0 ? (Buffers.UploadLater(MemoryMarshal.AsBytes(list), VkBufferUsageFlags.IndexBufferBit, "terrain.indices"), list.Length) : (default, 0);
        cache[ratios] = indices;
        return indices;
    }

    /// Room for any stitching: the full grid, plus the fans along all four edges.
    private readonly uint[] _triangles = new uint[Quads * Quads * 6 + 4 * (Quads + 1) * 6];

    /// The triangles of a 64 x 64 grid with its edges stitched to the given ratios, skipping any that touch an invalid vertex
    /// (main thread). Counter-clockwise seen from above.
    private ReadOnlySpan<uint> Triangulate(int ratios, bool[]? valid, bool[]? flips)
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
            for (var x = x0; x < x1; x++)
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

        // DeathFromAbove's zip: walk the coarse vertices along the edge (every ratio-th one) and the grid row one in together,
        // advancing whichever side's next segment is centred first.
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

        return indices.AsSpan(0, count);
    }

    // --- Drawing. ---

    /// Draws the chosen patches. The pipeline is bound; push writes each patch's origin relative to the camera.
    public void Draw(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> inView, Action<float3> push)
    {
        foreach (var (patch, indices, count) in _drawList)
        {
            var offset = new float3((float)(patch.Origin.X - cx), (float)-cy, (float)(patch.Origin.Z - cz));
            if (!inView(offset + patch.Centre, patch.Radius + 2f))
                continue;
            push(offset);
            patch.Mesh.DrawWith(cmd, indices, count);
            patch.Insert?.Draw(cmd);
        }
    }

    private static (float3 Centre, float Radius) Bounds(TerrainVertex[] vertices)
    {
        var (min, max) = (new float3(float.MaxValue), new float3(float.MinValue));
        foreach (var v in vertices)
        {
            var p = v.Position;
            (min, max) = (new float3(MathF.Min(min.X, p.X), MathF.Min(min.Y, p.Y), MathF.Min(min.Z, p.Z)), new float3(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y), MathF.Max(max.Z, p.Z)));
        }

        var centre = (min + max) * 0.5f;
        var extent = max - centre;
        return (centre, MathF.Sqrt(extent.X * extent.X + extent.Y * extent.Y + extent.Z * extent.Z));
    }

    private static void Release(BufferEx buffer)
    {
        if (!buffer.IsNull())
            Gpu.Defer(buffer.Dispose);
    }

    public void Dispose()
    {
        foreach (var patch in _patches.Values)
            Release(patch);
        _patches.Clear();
        foreach (var (buffer, _) in _sharedIndices.Values)
            Release(buffer);
        _sharedIndices.Clear();
    }
}
