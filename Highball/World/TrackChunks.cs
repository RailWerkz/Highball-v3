using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's chunk meshes (TrackMeshes, kept in a TrackStore) on the GPU round the camera: each chunk's far mesh (beds, roads,
/// bridges) out to FarRadius, its near one (rails, and the tie and plate models placed as instances) out to NearRadius, past which the
/// ballast shader paints the track in. Read and decoded on worker threads, nearest first, a few uploaded a frame, and let go once
/// the camera's left them behind, so what's held and drawn follows the camera. From v2's NetworkMeshes.
public sealed class TrackChunks : IDisposable
{
    public float NearRadius { get; set; } = 1000f;
    public float FarRadius { get; set; } = 6000f;

    /// Out to here ties are the full model and have their plates; past it, a decimated tie and the plates as plain blocks.
    public float DetailRadius { get; set; } = 120f;
    public float PlateDetail { get; set; } = 120f;

    /// How far tie models are drawn at all; past it the ballast paints them (line.frag's TieReach, which must match).
    public const float TieReach = 1000f;

    private const int MaxUploadsPerFrame = 4;
    private const int MaxReading = 8;

    private sealed class Chunk
    {
        public Mesh? Far;
        public Mesh? Near;
        public int FarFades;
        public int NearFades;
        public bool HasFar;
        public bool HasNear;
        public BufferEx Ties;
        public BufferEx Plates;
        public int[] TieCells = [];
        public int[] PlateCells = [];
        /// Which build of the chunk (Built) each mesh is.
        public int FarBuilt, NearBuilt;
        public long Used;
    }

    /// How many times each chunk's been built again since the store was opened (Refresh).
    private readonly Dictionary<TrackMeshes.ChunkKey, int> _built = [];

    private int Built(TrackMeshes.ChunkKey key) => _built.GetValueOrDefault(key);

    private readonly TrackStore _store;
    private readonly Dictionary<TrackMeshes.ChunkKey, Chunk> _chunks = [];
    private readonly HashSet<(TrackMeshes.ChunkKey, bool)> _reading = [];
    private readonly ConcurrentQueue<(TrackMeshes.ChunkKey Key, bool Near, int Built, ChunkMesh? Mesh)> _read = new();
    private readonly List<(TrackMeshes.ChunkKey Key, bool Near)> _drawList = [];
    private readonly Model _tie;
    private readonly Model _tieFar;
    private readonly Model _plate;
    /// The tie plate past PlateDetail: a plain block the size of the full one (12 triangles, not 180).
    private readonly Mesh _plateFar;
    private readonly Texture2D _fallback = Texture2D.Solid(new byte4(40, 32, 26, 255));
    private long _frame;
    private readonly System.Diagnostics.Stopwatch _opened = System.Diagnostics.Stopwatch.StartNew();
    private bool _filled;

    public TrackTextures Textures { get; }

    public int DrawnChunks => _drawList.Count;

    /// Some chunks round the camera are still being read or put on the GPU.
    public bool Loading => !_read.IsEmpty || _reading.Count > 0;

    public TrackChunks(TrackStore store)
    {
        _store = store;
        _tie = Model.Load("Track/tie.glb");
        _tieFar = Model.Load("Track/tie_far.glb");
        _plate = Model.Load("Track/plate.glb");
        _plateFar = BlockMesh(_plate.Mesh.BoundsMin, _plate.Mesh.BoundsMax);
        Textures = new TrackTextures(_tie.Surfaces[0].Texture ?? _fallback, _plate.Surfaces[0].Texture ?? _fallback);
    }

    private static double Distance(TrackMeshes.ChunkKey k, double cx, double cz)
    {
        var (x0, z0) = (k.X * (double)TrackMeshes.ChunkSize, k.Z * (double)TrackMeshes.ChunkSize);
        var dx = Math.Max(0.0, Math.Max(x0 - cx, cx - (x0 + TrackMeshes.ChunkSize)));
        var dz = Math.Max(0.0, Math.Max(z0 - cz, cz - (z0 + TrackMeshes.ChunkSize)));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    /// Uploads what's been read, asks for what's come near (nearest first), and lets go of what's far. Main thread, once a frame.
    public void Update(double cx, double cz)
    {
        _frame++;
        Textures.Update();
        for (var n = 0; n < MaxUploadsPerFrame && _read.TryDequeue(out var read); n++)
        {
            _reading.Remove((read.Key, read.Near));
            // (Read before the chunk was built again: it's asked for again.)
            if (read.Built != Built(read.Key))
                continue;
            if (!_chunks.TryGetValue(read.Key, out var chunk))
                _chunks[read.Key] = chunk = new Chunk { Used = _frame };
            var built = read.Mesh;
            var mesh = built is { Indices.Length: > 0 } ? Mesh.Create<LineVertex>(built.Vertices, LineVertex.Layout, built.Indices, later: true) : null;
            if (mesh is not null)
                SetBounds(mesh, built!.Vertices);
            if (read.Near)
            {
                DropNear(chunk);
                chunk.Near = mesh;
                chunk.NearFades = built?.Fades ?? 0;
                chunk.Ties = built is { Ties.Length: > 0 } ? Buffers.UploadLater(MemoryMarshal.AsBytes(built.Ties.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "track.ties") : default;
                chunk.Plates = built is { Plates.Length: > 0 } ? Buffers.UploadLater(MemoryMarshal.AsBytes(built.Plates.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "track.plates") : default;
                chunk.TieCells = built?.TieCells ?? [];
                chunk.PlateCells = built?.PlateCells ?? [];
                chunk.HasNear = true;
                chunk.NearBuilt = read.Built;
            }
            else
            {
                chunk.Far?.Dispose();
                chunk.Far = mesh;
                chunk.FarFades = built?.Fades ?? 0;
                chunk.HasFar = true;
                chunk.FarBuilt = read.Built;
            }
        }

        _drawList.Clear();
        var wanted = new List<(TrackMeshes.ChunkKey Key, bool Near, double Priority)>();
        foreach (var key in _store.ChunkKeys)
        {
            var distance = Distance(key, cx, cz);
            if (distance > FarRadius * 1.1)
                continue;
            _chunks.TryGetValue(key, out var chunk);
            if (chunk is not null)
                chunk.Used = _frame;

            // (One built again is drawn as it was until it's read again.)
            var built = Built(key);
            if (chunk is not { HasFar: true } || chunk.FarBuilt != built)
                wanted.Add((key, false, distance + NearRadius));
            if (chunk is { HasFar: true } && distance < FarRadius)
                _drawList.Add((key, false));

            if (distance < NearRadius * 1.2)
            {
                if (chunk is not { HasNear: true } || chunk.NearBuilt != built)
                    wanted.Add((key, true, distance));
                if (chunk is { HasNear: true } && distance < NearRadius)
                    _drawList.Add((key, true));
            }
            else if (chunk is not null && distance > NearRadius * 1.5)
                DropNear(chunk);
        }

        if (!_filled && wanted.Count == 0 && _drawList.Count > 0)
        {
            _filled = true;
            RailWerkz.Core.Logging.Log.Info($"Track: the {_drawList.Count} chunks round the camera drawn {_opened.ElapsedMilliseconds} ms after the track was ready");
        }

        foreach (var (key, near, _) in wanted.Where(w => !_reading.Contains((w.Key, w.Near)) && _store.HasChunk(w.Key, w.Near)).OrderBy(w => w.Priority)
                     .Take(Math.Max(0, MaxReading - _reading.Count)).ToList())
        {
            _reading.Add((key, near));
            var built = Built(key);
            Task.Run(() =>
            {
                ChunkMesh? mesh = null;
                try
                {
                    mesh = _store.Chunk(key, near);
                }
                catch (Exception e)
                {
                    RailWerkz.Core.Logging.Log.Warn($"Track chunk {key}: {e.Message}");
                }

                _read.Enqueue((key, near, built, mesh));
            });
        }

        // A few a frame: freeing GPU buffers takes a fraction of a millisecond each.
        foreach (var (key, chunk) in _chunks.Where(c => _frame - c.Value.Used > 300).Take(4).ToList())
        {
            chunk.Far?.Dispose();
            DropNear(chunk);
            _chunks.Remove(key);
        }
    }

    /// Chunks built again round an edit: each read again, and drawn as it was till then.
    public void Refresh(IEnumerable<TrackMeshes.ChunkKey> keys)
    {
        foreach (var key in keys)
            _built[key] = Built(key) + 1;
    }

    /// Whether a chunk's drawn as it's built now, as far as it's drawn from there (or isn't anything any more).
    public bool Current(TrackMeshes.ChunkKey key, double cx, double cz)
    {
        if (!_store.HasChunk(key, false))
            return true;
        var distance = Distance(key, cx, cz);
        var chunk = _chunks.GetValueOrDefault(key);
        return (distance >= FarRadius || chunk is { HasFar: true } && chunk.FarBuilt == Built(key)) &&
               (distance >= NearRadius || chunk is { HasNear: true } && chunk.NearBuilt == Built(key));
    }

    private static void DropNear(Chunk chunk)
    {
        chunk.Near?.Dispose();
        chunk.Near = null;
        Release(chunk.Ties);
        chunk.Ties = default;
        Release(chunk.Plates);
        chunk.Plates = default;
        chunk.HasNear = false;
    }

    // --- Drawing. ---

    /// A chunk mesh's offset from the camera, if any of it is in view.
    private static bool InView(Mesh mesh, TrackMeshes.ChunkKey key, double cx, double cy, double cz, Func<float3, float, bool> inView, out float3 offset)
    {
        var origin = TrackMeshes.OriginOf(key);
        offset = new float3((float)(origin.X - cx), (float)-cy, (float)(origin.Z - cz));
        return inView(offset + (mesh.BoundsMin + mesh.BoundsMax) * 0.5f, MathEx.Length(mesh.BoundsMax - mesh.BoundsMin) * 0.5f);
    }

    /// The beds' fades into the ground, with their own pipeline bound, before DrawLines.
    public void DrawFades(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> inView, Action<float3> push)
    {
        foreach (var (key, near) in _drawList)
        {
            var chunk = _chunks[key];
            var mesh = near ? chunk.Near : chunk.Far;
            var fades = near ? chunk.NearFades : chunk.FarFades;
            if (mesh is null || fades == 0 || !InView(mesh, key, cx, cy, cz, inView, out var offset))
                continue;
            push(offset);
            mesh.DrawRange(cmd, mesh.IndexCount - fades, fades);
        }
    }

    /// The far meshes and the rails, with the line pipeline bound; push writes each chunk's origin relative to the camera.
    public void DrawLines(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> inView, Action<float3> push)
    {
        foreach (var (key, near) in _drawList)
        {
            var chunk = _chunks[key];
            var mesh = near ? chunk.Near : chunk.Far;
            if (mesh is null || !InView(mesh, key, cx, cy, cz, inView, out var offset))
                continue;
            push(offset);
            mesh.DrawRange(cmd, 0, mesh.IndexCount - (near ? chunk.NearFades : chunk.FarFades));
        }
    }

    /// The ties and tie plates with the part pipeline bound, cell by cell: the full tie and its plates out to DetailRadius, then the
    /// plain tie out to TieReach, past which the ballast paints them. bind: binds a part's textures.
    public void DrawParts(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> inView, Action<float3> push, Action<TextureBinding> bind)
    {
        bind(Textures.Ties);
        DrawInstances(cmd, cx, cy, cz, inView, push, c => (c.Ties, c.TieCells), d => d < DetailRadius ? _tie.Mesh : _tieFar.Mesh);
        bind(Textures.Plates);
        DrawInstances(cmd, cx, cy, cz, inView, push, c => (c.Plates, c.PlateCells), d => d < PlateDetail ? _plate.Mesh : _plateFar);
    }

    private void DrawInstances(CommandBuffer cmd, double cx, double cy, double cz, Func<float3, float, bool> inView, Action<float3> push,
        Func<Chunk, (BufferEx, int[])> instances, Func<double, Mesh?> meshFor)
    {
        const int cells = TrackMeshes.Cells;
        const float cellSize = TrackMeshes.CellSize;
        foreach (var (key, near) in _drawList)
        {
            if (!near)
                continue;
            var chunk = _chunks[key];
            var (buffer, starts) = instances(chunk);
            if (starts.Length == 0 || starts[^1] == 0 || chunk.Near is not { } lines)
                continue;

            var origin = TrackMeshes.OriginOf(key);
            // Each cell's sphere: the cell's square, as high as the chunk's track reaches.
            var height = (lines.BoundsMin.Y + lines.BoundsMax.Y) * 0.5f - (float)cy;
            var radius = cellSize * 0.75f + (lines.BoundsMax.Y - lines.BoundsMin.Y) * 0.5f + 3f;
            var pushed = false;

            // Runs of cells wanting the same mesh go in one draw.
            Mesh? runMesh = null;
            var runStart = 0;
            for (var c = 0; c <= cells * cells; c++)
            {
                Mesh? mesh = null;
                if (c < cells * cells)
                {
                    var x0 = origin.X + c % cells * cellSize;
                    var z0 = origin.Z + c / cells * cellSize;
                    var dx = Math.Max(0.0, Math.Max(x0 - cx, cx - (x0 + cellSize)));
                    var dz = Math.Max(0.0, Math.Max(z0 - cz, cz - (z0 + cellSize)));
                    var distance = Math.Sqrt(dx * dx + dz * dz);
                    var centre = new float3((float)(x0 + cellSize * 0.5f - cx), height, (float)(z0 + cellSize * 0.5f - cz));
                    mesh = distance < TieReach && inView(centre, radius) ? meshFor(distance) : null;
                }

                if (mesh == runMesh)
                    continue;

                if (runMesh is not null && starts[c] > starts[runStart])
                {
                    if (!pushed)
                    {
                        push(new float3((float)(origin.X - cx), (float)-cy, (float)(origin.Z - cz)));
                        pushed = true;
                    }

                    runMesh.DrawInstanced(cmd, buffer, starts[c] - starts[runStart], starts[runStart]);
                }

                runMesh = mesh;
                runStart = c;
            }
        }
    }

    /// Where a mesh's vertices reach, for leaving it out when it's out of view.
    private static void SetBounds(Mesh mesh, LineVertex[] vertices)
    {
        var (min, max) = (new float3(float.MaxValue), new float3(float.MinValue));
        foreach (var vertex in vertices)
        {
            var p = vertex.Position;
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                continue;
            min = new float3(MathF.Min(min.X, p.X), MathF.Min(min.Y, p.Y), MathF.Min(min.Z, p.Z));
            max = new float3(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y), MathF.Max(max.Z, p.Z));
        }

        (mesh.BoundsMin, mesh.BoundsMax) = (min, max);
    }

    /// A plain block filling a box (model space), its faces each mapped over the whole texture.
    private static Mesh BlockMesh(float3 min, float3 max)
    {
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        void Face(float3 a, float3 b, float3 c, float3 d, float3 n)
        {
            var first = (uint)vertices.Count;
            vertices.Add(new Vertex(a, n, new float2(0f, 1f)));
            vertices.Add(new Vertex(b, n, new float2(1f, 1f)));
            vertices.Add(new Vertex(c, n, new float2(1f, 0f)));
            vertices.Add(new Vertex(d, n, new float2(0f, 0f)));
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        var (l, h) = (min, max);
        Face(new(l.X, h.Y, h.Z), new(h.X, h.Y, h.Z), new(h.X, h.Y, l.Z), new(l.X, h.Y, l.Z), new(0f, 1f, 0f));
        Face(new(l.X, l.Y, h.Z), new(h.X, l.Y, h.Z), new(h.X, h.Y, h.Z), new(l.X, h.Y, h.Z), new(0f, 0f, 1f));
        Face(new(h.X, l.Y, l.Z), new(l.X, l.Y, l.Z), new(l.X, h.Y, l.Z), new(h.X, h.Y, l.Z), new(0f, 0f, -1f));
        Face(new(h.X, l.Y, h.Z), new(h.X, l.Y, l.Z), new(h.X, h.Y, l.Z), new(h.X, h.Y, h.Z), new(1f, 0f, 0f));
        Face(new(l.X, l.Y, l.Z), new(l.X, l.Y, h.Z), new(l.X, h.Y, h.Z), new(l.X, h.Y, l.Z), new(-1f, 0f, 0f));
        Face(new(l.X, l.Y, l.Z), new(h.X, l.Y, l.Z), new(h.X, l.Y, h.Z), new(l.X, l.Y, h.Z), new(0f, -1f, 0f));
        return Mesh.Create(CollectionsMarshal.AsSpan(vertices), CollectionsMarshal.AsSpan(indices));
    }

    private static void Release(BufferEx buffer)
    {
        if (!buffer.IsNull())
            Gpu.Defer(buffer.Dispose);
    }

    public void Dispose()
    {
        foreach (var chunk in _chunks.Values)
        {
            chunk.Far?.Dispose();
            DropNear(chunk);
        }

        _chunks.Clear();
        _tie.Dispose();
        _tieFar.Dispose();
        _plate.Dispose();
        _plateFar.Dispose();
        _fallback.Dispose();
        Textures.Dispose();
    }
}
