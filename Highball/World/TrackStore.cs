using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RailWerkz.Network;

namespace Highball.World;

/// What the track build makes that's drawn, kept: the ground shaped to carry the track (every tile's coarse heights, and the shaped
/// tiles' change from the ground as built, at every sample), the ground round the bridge ends shaped finer (DetailRegions), each
/// chunk's meshes (TrackMeshes), which paved surfaces the crossings are laid with, and the finished track's print (TrackPrint: each
/// line's shape, for drawing it picked and for rebuilding round an edit), and the route it's all built from. Everything but the coarse heights is held compressed, and
/// read (out of memory, or out of the cache file) only when it's asked for, on any thread.
///
/// Kept in the route's Cache/Track.bin with the route's hash and Version, and read back on a later open (Open; of another route, it's
/// rebuilt round what differs, from the route it holds): the entries, then their index, which the header points to. A rebuild round an edit adds the entries it changed to the end with a new
/// index after them (SaveChanges); the file's written again whole once more of it is old than kept.
public sealed class TrackStore : IDisposable
{
    /// Goes up whenever what's built or how it's kept changes, so an older cache is built again.
    public const int Version = 6;

    private const ulong Magic = 0x3356_4B43_5254_4248; // "HBTRCKV3"
    private const int HeaderLength = 8 + 4 + 8 + 8 + 4;

    private enum Kind : byte { Shaped, Detail, Chunk, Line, WayLines, Coarse, Things, Cell, Info }

    private readonly record struct Key(Kind Kind, int A, int B, int C);

    /// Held compressed: in memory (Data, not yet saved), or in a file at Offset (the one it was in when it was read or saved, so a reader
    /// never reads one entry's place in another file).
    private readonly record struct Entry(byte[]? Data, SafeFileHandle? File, long Offset, int Length);

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();
    private readonly ConcurrentDictionary<CellId, float[]> _coarse = new();
    private SafeFileHandle? _file;
    /// Every file entries were read from, let go when the store is.
    private readonly List<SafeFileHandle> _files = [];
    /// Bytes of the file nothing points to any more.
    private long _stale;

    /// Which paved surface each crossing's laid with (SurfaceTextures.Use), by its id.
    public Dictionary<long, int> Surfaces { get; set; } = [];

    /// Which materials there were when it was built (SurfaceTextures.ListHash): the chunks' meshes carry each one's number, its place
    /// in that list, so with one added or taken away they'd be drawn in the wrong ones.
    public ulong Materials { get; set; }

    /// Every chunk anything's built in (some may not be built yet, while the build's running).
    public IReadOnlyCollection<TrackMeshes.ChunkKey> ChunkKeys { get; set; } = [];

    /// The detail regions there are.
    public IReadOnlyList<NetworkLines.DetailRegion> Details { get; set; } = [];

    /// Bytes held compressed, in memory or on disk.
    public long Bytes => _entries.Values.Sum(e => (long)e.Length);

    // --- Putting things in (the build, and rebuilds round edits). ---

    public void PutCoarse(CellId tile, float[] heights)
    {
        _coarse[tile] = heights;
        Put(new Key(Kind.Coarse, tile.I, tile.J, 0), MemoryMarshal.AsBytes(heights.AsSpan()));
    }

    public void PutShaped(CellId tile, float[] change) => Put(new Key(Kind.Shaped, tile.I, tile.J, 0), MemoryMarshal.AsBytes(change.AsSpan()));

    public void PutDetail(NetworkLines.DetailRegion region, float[] heights) =>
        Put(new Key(Kind.Detail, region.Cx, region.Cz, region.Sub), MemoryMarshal.AsBytes(heights.AsSpan()));

    public void RemoveDetail(NetworkLines.DetailRegion region) => Remove(new Key(Kind.Detail, region.Cx, region.Cz, region.Sub));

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

    public void RemoveChunk(TrackMeshes.ChunkKey key)
    {
        Remove(new Key(Kind.Chunk, key.X, key.Z, 0));
        Remove(new Key(Kind.Chunk, key.X, key.Z, 1));
    }

    private static Key LineKey(long name) => new(Kind.Line, (int)(name >> 32), (int)name, 0);

    /// A finished line's print, by its name.
    public void PutLine(TrackPrint.Line line) => Put(LineKey(line.Name), TrackPrint.Write(line));

    public void RemoveLine(long name) => Remove(LineKey(name));

    /// Which finished lines each way of the route became, by name.
    public void PutWayLines(Dictionary<long, long[]> map)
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
        _wayLines = map;
    }

    /// The print's things (TrackPrint.Things).
    public void PutThings(TrackPrint print) => Put(new Key(Kind.Things, 0, 0, 0), print.WriteThings());

    /// The route it's built from: its facts, and the cells that aren't those of had (the route it was built from before), by key.
    public void PutRoute(RouteState route, RouteState? had)
    {
        var w = new NetWriter().Reset();
        route.Info.Write(w);
        Put(new Key(Kind.Info, 0, 0, 0), w.Span);
        foreach (var (key, cell) in route.Cells)
            if (!ReferenceEquals(had?.Cells.GetValueOrDefault(key), cell))
                Put(new Key(Kind.Cell, key.I, key.J, 0), cell.Bytes);
        foreach (var key in had?.Cells.Keys.Where(k => !route.Cells.ContainsKey(k)) ?? [])
            Remove(new Key(Kind.Cell, key.I, key.J, 0));
    }

    /// The route it's built from, read back.
    public RouteState? Route()
    {
        if (Read(new Key(Kind.Info, 0, 0, 0)) is not { } info)
            return null;
        var r = NetReader.Raw(info);
        var cells = _entries.Keys.Where(k => k.Kind == Kind.Cell).Select(k => RouteCell.Decode(Read(k))).ToList();
        return new RouteState(RouteInfo.Read(ref r), cells);
    }

    private void Put(Key key, ReadOnlySpan<byte> raw)
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(raw);
        if (_entries.TryGetValue(key, out var old) && old.Data is null)
            Interlocked.Add(ref _stale, old.Length);
        _entries[key] = new Entry(packed.ToArray(), null, 0, (int)packed.Length);
    }

    private void Remove(Key key)
    {
        if (_entries.TryRemove(key, out var old) && old.Data is null)
            Interlocked.Add(ref _stale, old.Length);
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

    public TrackPrint.Line? Line(long name) => Read(LineKey(name)) is { } raw ? TrackPrint.ReadLine(raw) : null;

    /// The whole print read back: every line's (side by side), and the things.
    public TrackPrint Print()
    {
        var print = new TrackPrint();
        var keys = _entries.Keys.Where(k => k.Kind == Kind.Line).ToArray();
        var lines = new TrackPrint.Line[keys.Length];
        Parallel.For(0, keys.Length, i => lines[i] = TrackPrint.ReadLine(Read(keys[i])!));
        foreach (var line in lines)
            print.Lines[line.Name] = line;
        if (Read(new Key(Kind.Things, 0, 0, 0)) is { } things)
            print.ReadThings(things);
        return print;
    }

    private Dictionary<long, long[]>? _wayLines;

    /// The finished lines a way became, by name (read the first time it's asked).
    public long[] LinesOf(long way)
    {
        if (_wayLines is null)
        {
            var map = new Dictionary<long, long[]>();
            if (Read(new Key(Kind.WayLines, 0, 0, 0)) is { } raw)
            {
                using var r = new BinaryReader(new MemoryStream(raw));
                for (var n = r.ReadInt32(); n > 0; n--)
                {
                    var id = r.ReadInt64();
                    var lines = new long[r.ReadInt32()];
                    for (var i = 0; i < lines.Length; i++)
                        lines[i] = r.ReadInt64();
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
        using var deflate = new ZLibStream(new MemoryStream(entry.Data ?? Packed(entry)), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        deflate.CopyTo(raw);
        return raw.ToArray();
    }

    private byte[] Packed(Entry entry)
    {
        var packed = new byte[entry.Length];
        RandomAccess.Read(entry.File!, packed, entry.Offset);
        return packed;
    }

    // --- The cache file. ---

    /// Where a route's cache is.
    public static string PathFor(string routeFolder) => Path.Combine(routeFolder, "Cache", "Track.bin");

    /// Writes everything to a new file, put in place of any old one once it's whole.
    public void Save(string path, ulong routeHash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".part";
        var placed = new List<(Key, Entry)>();
        using (var file = File.OpenHandle(temporary, FileMode.Create, FileAccess.ReadWrite))
        {
            var offset = (long)HeaderLength;
            foreach (var (key, entry) in _entries.ToArray())
            {
                var packed = entry.Data ?? Packed(entry);
                RandomAccess.Write(file, packed, offset);
                placed.Add((key, new Entry(null, null, offset, packed.Length)));
                offset += packed.Length;
            }

            WriteIndex(file, offset, placed, routeHash);
        }

        // (The old one's taken out of the way first: anything still reading it goes on doing so.)
        if (File.Exists(path))
            File.Delete(path);
        File.Move(temporary, path);
        _files.Add(_file = OpenFile(path));
        foreach (var (key, entry) in placed)
            _entries[key] = entry with { File = _file };
        _stale = 0;
    }

    /// The entries put in since the file was written, added to its end with an index after them, then the header pointed at that and
    /// the route's hash now; or the whole file written again, if it's never been, or more of it would be old than kept.
    public void SaveChanges(string path, ulong routeHash)
    {
        var entries = _entries.ToArray();
        if (_file is null || _stale > entries.Sum(e => (long)e.Value.Length))
        {
            Save(path, routeHash);
            return;
        }

        // (The index there now is old once the new one's written.)
        var end = RandomAccess.GetLength(_file);
        var offset = end;
        var placed = new List<(Key, Entry)>();
        foreach (var (key, entry) in entries)
        {
            if (entry.Data is not { } packed)
            {
                placed.Add((key, entry));
                continue;
            }

            RandomAccess.Write(_file, packed, offset);
            placed.Add((key, new Entry(null, _file, offset, packed.Length)));
            offset += packed.Length;
        }

        if (ReadHeader(_file) is { } old)
            _stale += end - old.HeadAt;
        WriteIndex(_file, offset, placed, routeHash);
        foreach (var (key, entry) in placed)
            _entries[key] = entry;
    }

    private static SafeFileHandle OpenFile(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);

    /// The index (the surfaces, the chunks' and details' lists, then every entry's key and place) at offset, and then the header
    /// pointing to it, last, so the file holds the old or the new and never half of each.
    private void WriteIndex(SafeFileHandle file, long offset, List<(Key Key, Entry Entry)> entries, ulong routeHash)
    {
        using var head = new MemoryStream();
        using (var deflate = new ZLibStream(head, CompressionLevel.Fastest, leaveOpen: true))
        using (var h = new BinaryWriter(deflate))
        {
            h.Write(Materials);
            h.Write(Surfaces.Count);
            foreach (var (owner, number) in Surfaces)
            {
                h.Write(owner);
                h.Write(number);
            }

            var chunks = ChunkKeys.ToArray();
            h.Write(chunks.Length);
            foreach (var key in chunks)
            {
                h.Write(key.X);
                h.Write(key.Z);
            }

            var details = Details.ToArray();
            h.Write(details.Length);
            foreach (var region in details)
            {
                h.Write(region.Cx);
                h.Write(region.Cz);
                h.Write(region.Sub);
            }

            h.Write(entries.Count);
            foreach (var (key, entry) in entries)
            {
                h.Write((byte)key.Kind);
                h.Write(key.A);
                h.Write(key.B);
                h.Write(key.C);
                h.Write(entry.Offset);
                h.Write(entry.Length);
            }
        }

        RandomAccess.Write(file, head.GetBuffer().AsSpan(0, (int)head.Length), offset);
        RandomAccess.FlushToDisk(file);
        var header = new byte[HeaderLength];
        BitConverter.TryWriteBytes(header.AsSpan(0), Magic);
        BitConverter.TryWriteBytes(header.AsSpan(8), Version);
        BitConverter.TryWriteBytes(header.AsSpan(12), routeHash);
        BitConverter.TryWriteBytes(header.AsSpan(20), offset);
        BitConverter.TryWriteBytes(header.AsSpan(28), (int)head.Length);
        RandomAccess.Write(file, header, 0);
        RandomAccess.FlushToDisk(file);
        Hash = routeHash;
    }

    /// The route's hash and the index's place and length, if the file's this Version's.
    private static (ulong Hash, long HeadAt, int HeadLength)? ReadHeader(SafeFileHandle file)
    {
        var header = new byte[HeaderLength];
        if (RandomAccess.Read(file, header, 0) != HeaderLength || BitConverter.ToUInt64(header, 0) != Magic || BitConverter.ToInt32(header, 8) != Version)
            return null;
        return (BitConverter.ToUInt64(header, 12), BitConverter.ToInt64(header, 20), BitConverter.ToInt32(header, 28));
    }

    /// The hash of the route it's built from, as last saved.
    public ulong Hash { get; private set; }

    /// The cache at path, if it's there and was made by this Version; null otherwise.
    public static TrackStore? Open(string path)
    {
        if (!File.Exists(path))
            return null;
        var file = OpenFile(path);
        try
        {
            if (ReadHeader(file) is not { } header)
            {
                file.Dispose();
                return null;
            }

            var headBytes = new byte[header.HeadLength];
            RandomAccess.Read(file, headBytes, header.HeadAt);
            var store = new TrackStore { _file = file, Hash = header.Hash };
            store._files.Add(file);
            using var h = new BinaryReader(new ZLibStream(new MemoryStream(headBytes), CompressionMode.Decompress));
            store.Materials = h.ReadUInt64();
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

            var kept = 0L;
            for (var count = h.ReadInt32(); count > 0; count--)
            {
                var key = new Key((Kind)h.ReadByte(), h.ReadInt32(), h.ReadInt32(), h.ReadInt32());
                var entry = new Entry(null, file, h.ReadInt64(), h.ReadInt32());
                store._entries[key] = entry;
                kept += entry.Length;
            }

            store._stale = Math.Max(0, header.HeadAt - HeaderLength - kept);
            var coarse = store._entries.Keys.Where(k => k.Kind == Kind.Coarse).ToArray();
            Parallel.ForEach(coarse, k => store._coarse[new CellId(k.A, k.B)] = MemoryMarshal.Cast<byte, float>(store.Read(k)).ToArray());
            return store;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            file.Dispose();
            RailWerkz.Core.Logging.Log.Warn($"Track cache {path}: {e.Message}; building it again");
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var file in _files)
            file.Dispose();
    }
}
