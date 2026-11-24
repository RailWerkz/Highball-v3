using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Highball.World;

/// What the track build makes that's drawn, kept: the ground shaped to carry the track (every tile's coarse heights, and the shaped
/// tiles' change from the ground as built, at every sample), the ground round the bridge ends shaped finer (DetailRegions), each
/// chunk's meshes (TrackMeshes), and which paved surfaces the crossings are laid with. Everything but the coarse heights is held
/// compressed, and read (out of memory, or out of the cache file) only when it's asked for, on any thread.
///
/// Saved once whole to the route's Cache/Track.bin with the route's hash and Version, and read back on a later open of the same route
/// (Open): the file's index is read at once, the rest as it's wanted.
public sealed class TrackStore : IDisposable
{
    /// Goes up whenever what's built or how it's kept changes, so an older cache is built again.
    public const int Version = 2;

    private const ulong Magic = 0x3156_4B43_5254_4248; // "HBTRCKV1"

    private enum Kind : byte { Shaped, Detail, Chunk, Line, WayLines }

    private readonly record struct Key(Kind Kind, int A, int B, int C);

    /// Held compressed: in memory (Data), or in the file at Offset.
    private readonly record struct Entry(byte[]? Data, long Offset, int Length);

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();
    private readonly ConcurrentDictionary<CellId, float[]> _coarse = new();
    private SafeFileHandle? _file;

    /// Which paved surface each crossing's laid with (SurfaceTextures.Use), by its id.
    public Dictionary<long, int> Surfaces { get; set; } = [];

    /// Every chunk anything's built in (some may not be built yet, while the build's running).
    public IReadOnlyCollection<TrackMeshes.ChunkKey> ChunkKeys { get; set; } = [];

    /// The detail regions there are.
    public IReadOnlyList<NetworkLines.DetailRegion> Details { get; set; } = [];

    /// Bytes held compressed, in memory or on disk.
    public long Bytes => _entries.Values.Sum(e => (long)e.Length);

    // --- Putting things in (the build). ---

    public void PutCoarse(CellId tile, float[] heights) => _coarse[tile] = heights;

    public void PutShaped(CellId tile, float[] change) => Put(new Key(Kind.Shaped, tile.I, tile.J, 0), MemoryMarshal.AsBytes(change.AsSpan()));

    public void PutDetail(NetworkLines.DetailRegion region, float[] heights) =>
        Put(new Key(Kind.Detail, region.Cx, region.Cz, region.Sub), MemoryMarshal.AsBytes(heights.AsSpan()));

    public void PutChunk(TrackMeshes.ChunkKey key, bool near, ChunkMesh mesh)
    {
        using var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            void Write<T>(T[] items) where T : unmanaged
            {
                w.Write(items.Length);
                w.Write(MemoryMarshal.AsBytes(items.AsSpan()));
            }

            Write(mesh.Vertices);
            Write(mesh.Indices);
            w.Write(mesh.Fades);
            Write(mesh.Ties);
            Write(mesh.Plates);
            Write(mesh.TieCells);
            Write(mesh.PlateCells);
        }

        Put(new Key(Kind.Chunk, key.X, key.Z, near ? 1 : 0), bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
    }

    /// A finished line's shape (plan and formation height at each point) and how wide its top is, for drawing it picked.
    public void PutLine(NetworkLine line)
    {
        var n = line.X.Length;
        var raw = new byte[8 + 8 + 4 + 4 + n * 12];
        var (ox, oz) = (n > 0 ? line.X[0] : 0.0, n > 0 ? line.Z[0] : 0.0);
        BitConverter.TryWriteBytes(raw.AsSpan(0), ox);
        BitConverter.TryWriteBytes(raw.AsSpan(8), oz);
        BitConverter.TryWriteBytes(raw.AsSpan(16), line.Rail ? line.BallastHalfTop : Math.Max(line.Width * 0.5f, 2f));
        BitConverter.TryWriteBytes(raw.AsSpan(20), n);
        var at = 24;
        for (var i = 0; i < n; i++, at += 12)
        {
            BitConverter.TryWriteBytes(raw.AsSpan(at), (float)(line.X[i] - ox));
            BitConverter.TryWriteBytes(raw.AsSpan(at + 4), (float)(line.Z[i] - oz));
            BitConverter.TryWriteBytes(raw.AsSpan(at + 8), line.Y[i]);
        }

        Put(new Key(Kind.Line, line.Index, 0, 0), raw);
    }

    /// Which finished lines each way of the route became.
    public void PutWayLines(Dictionary<long, int[]> map)
    {
        using var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(map.Count);
            foreach (var (way, lines) in map)
            {
                w.Write(way);
                w.Write(lines.Length);
                foreach (var line in lines)
                    w.Write(line);
            }
        }

        Put(new Key(Kind.WayLines, 0, 0, 0), bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
    }

    private void Put(Key key, ReadOnlySpan<byte> raw)
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(raw);
        _entries[key] = new Entry(packed.ToArray(), 0, (int)packed.Length);
    }

    // --- Taking things out (any thread). ---

    public float[]? Coarse(CellId tile) => _coarse.GetValueOrDefault(tile);

    /// A shaped tile's change from the ground as built, at every sample; null where the track doesn't shape it.
    public float[]? Shaped(CellId tile) => Read(new Key(Kind.Shaped, tile.I, tile.J, 0)) is { } bytes ? MemoryMarshal.Cast<byte, float>(bytes).ToArray() : null;

    public float[]? Detail(NetworkLines.DetailRegion region) =>
        Read(new Key(Kind.Detail, region.Cx, region.Cz, region.Sub)) is { } bytes ? MemoryMarshal.Cast<byte, float>(bytes).ToArray() : null;

    public bool HasChunk(TrackMeshes.ChunkKey key, bool near) => _entries.ContainsKey(new Key(Kind.Chunk, key.X, key.Z, near ? 1 : 0));

    public ChunkMesh? Chunk(TrackMeshes.ChunkKey key, bool near)
    {
        if (Read(new Key(Kind.Chunk, key.X, key.Z, near ? 1 : 0)) is not { } bytes)
            return null;
        var at = 0;
        T[] Take<T>() where T : unmanaged
        {
            var count = BitConverter.ToInt32(bytes, at);
            at += 4;
            var size = count * Marshal.SizeOf<T>();
            var items = MemoryMarshal.Cast<byte, T>(bytes.AsSpan(at, size)).ToArray();
            at += size;
            return items;
        }

        var vertices = Take<LineVertex>();
        var indices = Take<uint>();
        var fades = BitConverter.ToInt32(bytes, at);
        at += 4;
        return new ChunkMesh(vertices, indices, fades, Take<TieInstance>(), Take<TieInstance>(), Take<int>(), Take<int>());
    }

    public readonly record struct LineShape(double OriginX, double OriginZ, float HalfWidth, float[] Points);

    /// A finished line's shape (Points: x, z relative to the origin, then height, at each point).
    public LineShape? Line(int index)
    {
        if (Read(new Key(Kind.Line, index, 0, 0)) is not { } raw)
            return null;
        var n = BitConverter.ToInt32(raw, 20);
        return new LineShape(BitConverter.ToDouble(raw, 0), BitConverter.ToDouble(raw, 8), BitConverter.ToSingle(raw, 16),
            MemoryMarshal.Cast<byte, float>(raw.AsSpan(24, n * 12)).ToArray());
    }

    private Dictionary<long, int[]>? _wayLines;

    /// The finished lines a way became (read the first time it's asked).
    public int[] LinesOf(long way)
    {
        if (_wayLines is null)
        {
            var map = new Dictionary<long, int[]>();
            if (Read(new Key(Kind.WayLines, 0, 0, 0)) is { } raw)
            {
                using var r = new BinaryReader(new MemoryStream(raw));
                for (var n = r.ReadInt32(); n > 0; n--)
                {
                    var id = r.ReadInt64();
                    var lines = new int[r.ReadInt32()];
                    for (var i = 0; i < lines.Length; i++)
                        lines[i] = r.ReadInt32();
                    map[id] = lines;
                }
            }

            _wayLines = map;
        }

        return _wayLines.GetValueOrDefault(way) ?? [];
    }

    private byte[]? Read(Key key)
    {
        if (!_entries.TryGetValue(key, out var entry))
            return null;
        var packed = entry.Data;
        if (packed is null)
        {
            packed = new byte[entry.Length];
            RandomAccess.Read(_file!, packed, entry.Offset);
        }

        using var deflate = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        deflate.CopyTo(raw);
        return raw.ToArray();
    }

    // --- The cache file. ---

    /// Where a route's cache is.
    public static string PathFor(string routeFolder) => Path.Combine(routeFolder, "Cache", "Track.bin");

    /// Writes everything to the file (a new one, put in place of any old one once it's whole): the header, the coarse heights, the
    /// surfaces, the chunks' and details' lists, the index, then every entry.
    public void Save(string path, ulong routeHash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".part";
        var entries = _entries.ToArray();
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        using (var w = new BinaryWriter(stream))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(routeHash);

            using (var head = new MemoryStream())
            {
                using (var deflate = new ZLibStream(head, CompressionLevel.Fastest, leaveOpen: true))
                using (var h = new BinaryWriter(deflate))
                {
                    h.Write(_coarse.Count);
                    foreach (var (tile, heights) in _coarse)
                    {
                        h.Write(tile.I);
                        h.Write(tile.J);
                        h.Write(heights.Length);
                        h.Write(MemoryMarshal.AsBytes(heights.AsSpan()));
                    }

                    h.Write(Surfaces.Count);
                    foreach (var (owner, number) in Surfaces)
                    {
                        h.Write(owner);
                        h.Write(number);
                    }

                    h.Write(ChunkKeys.Count);
                    foreach (var key in ChunkKeys)
                    {
                        h.Write(key.X);
                        h.Write(key.Z);
                    }

                    h.Write(Details.Count);
                    foreach (var region in Details)
                    {
                        h.Write(region.Cx);
                        h.Write(region.Cz);
                        h.Write(region.Sub);
                    }

                    h.Write(entries.Length);
                    foreach (var (key, entry) in entries)
                    {
                        h.Write((byte)key.Kind);
                        h.Write(key.A);
                        h.Write(key.B);
                        h.Write(key.C);
                        h.Write(entry.Length);
                    }
                }

                w.Write((int)head.Length);
                w.Write(head.GetBuffer(), 0, (int)head.Length);
            }

            foreach (var (_, entry) in entries)
                w.Write(entry.Data!);
        }

        File.Move(temporary, path, overwrite: true);

        // From now on read out of the file, as a later open would: the memory's let go.
        _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        var offset = new FileInfo(path).Length - entries.Sum(e => (long)e.Value.Length);
        foreach (var (key, entry) in entries)
        {
            _entries[key] = new Entry(null, offset, entry.Length);
            offset += entry.Length;
        }
    }

    /// The cache at path, if it's there and was made from a route with this hash by this Version; null otherwise.
    public static TrackStore? Open(string path, ulong routeHash)
    {
        if (!File.Exists(path))
            return null;
        var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            var fixedPart = new byte[8 + 4 + 8 + 4];
            if (RandomAccess.Read(file, fixedPart, 0) != fixedPart.Length || BitConverter.ToUInt64(fixedPart, 0) != Magic ||
                BitConverter.ToInt32(fixedPart, 8) != Version || BitConverter.ToUInt64(fixedPart, 12) != routeHash)
            {
                file.Dispose();
                return null;
            }

            var headLength = BitConverter.ToInt32(fixedPart, 20);
            var headBytes = new byte[headLength];
            RandomAccess.Read(file, headBytes, fixedPart.Length);
            var store = new TrackStore { _file = file };
            using var h = new BinaryReader(new ZLibStream(new MemoryStream(headBytes), CompressionMode.Decompress));
            for (var count = h.ReadInt32(); count > 0; count--)
            {
                var tile = new CellId(h.ReadInt32(), h.ReadInt32());
                var length = h.ReadInt32();
                store._coarse[tile] = MemoryMarshal.Cast<byte, float>(h.ReadBytes(length * 4)).ToArray();
            }

            for (var count = h.ReadInt32(); count > 0; count--)
                store.Surfaces[h.ReadInt64()] = h.ReadInt32();
            var keys = new List<TrackMeshes.ChunkKey>();
            for (var count = h.ReadInt32(); count > 0; count--)
                keys.Add(new TrackMeshes.ChunkKey(h.ReadInt32(), h.ReadInt32()));
            store.ChunkKeys = keys;
            var details = new List<NetworkLines.DetailRegion>();
            for (var count = h.ReadInt32(); count > 0; count--)
                details.Add(new NetworkLines.DetailRegion(h.ReadInt32(), h.ReadInt32(), h.ReadInt32()));
            store.Details = details;

            var offset = (long)fixedPart.Length + headLength;
            for (var count = h.ReadInt32(); count > 0; count--)
            {
                var key = new Key((Kind)h.ReadByte(), h.ReadInt32(), h.ReadInt32(), h.ReadInt32());
                var length = h.ReadInt32();
                store._entries[key] = new Entry(null, offset, length);
                offset += length;
            }

            return store;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            file.Dispose();
            RailWerkz.Core.Logging.Log.Warn($"Track cache {path}: {e.Message}; building it again");
            return null;
        }
    }

    public void Dispose() => _file?.Dispose();
}
