using System.Security.Cryptography;
using System.Text;
using Brutal;
using Brutal.MeshOptimizer;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// A piece's levels of detail: each a range of its index buffer (the first, all of it) and how far it's off its full shape at most
/// (metres): drawn at the coarsest whose error looks under a pixel where it is (VehicleMeshes).
public sealed record Detail((int First, int Count)[] Levels, float[] Errors)
{
    public static Detail Whole(int indices) => new([(0, indices)], [0f]);
}

/// A vehicle model's pieces made cheaper to draw (meshoptimizer), as it's read (in the background):
/// - each piece's triangles reordered for the GPU's vertex cache and then against overdraw, and its vertices into the order they're
///   first used;
/// - a dense model's (LodFloor triangles or more, all its pieces together) lower-detail versions of each of its pieces (its glass, lenses,
///   number faces and screens apart, and pieces too small to matter), each a share of its triangles chosen to keep its shape and its seams
///   (its normals and uvs weighed in), as more index ranges after its own into the same vertices: no more vertices or textures.
/// What's worked out is kept in UserData/MeshCache, keyed to the file (its path, size and time) and what was read of it, so it's done
/// once for each change of the file.
public static unsafe class MeshOptimize
{
    /// The lower levels: each one's share of a piece's triangles, and the most it may be off (a share of the piece's size) to get there.
    private static readonly (float Share, float Error)[] Levels = [(0.5f, 0.004f), (0.2f, 0.012f), (0.06f, 0.035f)];

    /// A model with fewer triangles gets no lower levels (too few to be worth it); nor does a piece with fewer than SmallPiece.
    private const int LodFloor = 4000, SmallPiece = 32;

    private const int CacheVersion = 1;

    /// How much a seam's normals (x, y, z) and uvs (u, v) count against collapsing across it, against its shape's error.
    private static readonly float[] AttributeWeights = [0.5f, 0.5f, 0.5f, 6f, 6f];

    /// meshopt_SimplifyPrune and meshopt_SimplifyPermissive (meshoptimizer.h; the binding has no names for them).
    private const int Prune = 1 << 3, Permissive = 1 << 5;

    /// A vertex as meshoptimizer's given it: its position, normal and uv, one after another.
    private const int Floats = 8;

    /// A model's pieces (each its shape, and whether it may have lower levels) made cheaper to draw: each its new shape and its levels.
    /// key: what decides the pieces besides the file (what of it was read), for the cache.
    public static List<(ModelFile.Shape Shape, Detail Detail)> Process(string file, string key, IReadOnlyList<(ModelFile.Shape Shape, bool Lods)> pieces)
    {
        var lods = pieces.Sum(p => (long)p.Shape.Indices.Length / 3) >= LodFloor;
        var path = CachePath(file, key, pieces, lods);
        if (path is not null && TryRead(path, pieces) is { } cached)
            return cached;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var done = new List<(ModelFile.Shape, Detail)>(pieces.Count);
        var kept = new List<(uint[] Remap, int Unique, uint[] Indices, Detail Detail)>(pieces.Count);
        foreach (var (shape, mayLod) in pieces)
        {
            var (remap, unique, indices, detail) = Piece(shape, lods && mayLod);
            kept.Add((remap, unique, indices, detail));
            done.Add((Apply(shape, remap, unique, indices), detail));
        }

        if (path is not null)
            Write(path, kept);
        var triangles = done.Sum(d => d.Item1.Indices.Length > 0 ? d.Item2.Levels[0].Count / 3 : 0);
        var coarsest = done.Sum(d => d.Item2.Levels[^1].Count / 3);
        Log.Info($"Vehicles: {Path.GetFileName(file)} optimized ({triangles} triangles{(lods ? $", {coarsest} at its coarsest" : "")}) in {clock.ElapsedMilliseconds} ms");
        return done;
    }

    /// One piece: its triangles reordered, its lower levels made (if it may have them), and its vertices' new order (old to new: ~0 for
    /// one no triangle uses) and how many there are.
    private static (uint[] Remap, int Unique, uint[] Indices, Detail Detail) Piece(ModelFile.Shape shape, bool lods)
    {
        var n = shape.Positions.Length;
        var interleaved = new float[n * Floats];
        for (var k = 0; k < n; k++)
        {
            var (p, q, uv) = (shape.Positions[k], shape.Normals[k], shape.Uvs[k]);
            var o = k * Floats;
            (interleaved[o], interleaved[o + 1], interleaved[o + 2]) = (p.X, p.Y, p.Z);
            (interleaved[o + 3], interleaved[o + 4], interleaved[o + 5]) = (q.X, q.Y, q.Z);
            (interleaved[o + 6], interleaved[o + 7]) = (uv.X, uv.Y);
        }

        var full = (uint[])shape.Indices.Clone();
        var count = full.Length;
        var stride = new ByteSize64(Floats * sizeof(float));
        var levels = new List<(int, int)> { (0, count) };
        var errors = new List<float> { 0f };
        var extra = new List<uint>();
        fixed (float* positions = interleaved)
        fixed (uint* all = full)
        fixed (float* weights = AttributeWeights)
        {
            if (count >= 3)
            {
                MeshOptimizer.OptimizeVertexCache((int*)all, (int*)all, count, n);
                MeshOptimizer.OptimizeOverdraw((int*)all, (int*)all, count, positions, n, stride, 1.05f);
            }

            if (lods && count / 3 >= SmallPiece)
            {
                // (Errors are a share of the piece's size: made metres, so pieces of a model are measured alike.)
                var scale = MeshOptimizer.SimplifyScale(positions, n, stride);
                var output = new uint[count];
                var last = count;
                foreach (var (share, error) in Levels)
                {
                    var target = Math.Max(3L, (long)(count * share) / 3 * 3);
                    var result = 0f;
                    long made;
                    fixed (uint* o = output)
                    {
                        // (Across seams too (Permissive): a model split at every hard edge and uv seam is otherwise all seams, and barely
                        // simplifies; its normals and uvs weighed in, a seam goes where crossing it changes them least; tiny loose bits
                        // under the error dropped (Prune).)
                        made = (long)MeshOptimizer.SimplifyWithAttributes((int*)o, (int*)all, count, positions, n, stride, positions + 3, stride, weights,
                            AttributeWeights.Length, null, target, error, Permissive | Prune, &result);
                        if (made >= 3)
                            MeshOptimizer.OptimizeVertexCache((int*)o, (int*)o, made, n);
                    }

                    // (No fewer than the level before: no use keeping it.)
                    if (made < 3 || made >= last)
                        break;
                    levels.Add((count + extra.Count, (int)made));
                    errors.Add(result * scale);
                    for (var i = 0; i < made; i++)
                        extra.Add(output[i]);
                    last = (int)made;
                }
            }
        }

        // (Every index, its own then its levels', and the vertices in the order they're first used.)
        var combined = new uint[count + extra.Count];
        full.CopyTo(combined, 0);
        extra.CopyTo(combined, count);
        var remap = new uint[n];
        long unique;
        fixed (uint* c = combined)
        fixed (uint* r = remap)
        {
            unique = (long)MeshOptimizer.OptimizeVertexFetchRemap((int*)r, (int*)c, combined.Length, n);
            MeshOptimizer.RemapIndexBuffer((int*)c, (int*)c, combined.Length, (int*)r);
        }

        return (remap, (int)unique, combined, new Detail([.. levels], [.. errors]));
    }

    /// A shape's vertices moved to where remap says (old to new; ~0 for one no triangle uses), with its new indices.
    private static ModelFile.Shape Apply(ModelFile.Shape shape, uint[] remap, int unique, uint[] indices)
    {
        var (positions, normals, uvs) = (new float3[unique], new float3[unique], new float2[unique]);
        for (var i = 0; i < remap.Length; i++)
            if (remap[i] != uint.MaxValue)
                (positions[remap[i]], normals[remap[i]], uvs[remap[i]]) = (shape.Positions[i], shape.Normals[i], shape.Uvs[i]);
        float[]? open = null;
        if (shape.Open is { } before)
        {
            open = new float[unique];
            for (var i = 0; i < remap.Length; i++)
                if (remap[i] != uint.MaxValue)
                    open[remap[i]] = before[i];
        }

        float2[]? worn = null;
        if (shape.Worn is { } was)
        {
            worn = new float2[unique];
            for (var i = 0; i < remap.Length; i++)
                if (remap[i] != uint.MaxValue)
                    worn[remap[i]] = was[i];
        }

        return new ModelFile.Shape(positions, normals, uvs, indices, open, worn);
    }

    // --- The cache. ---

    private static string? CachePath(string file, string key, IReadOnlyList<(ModelFile.Shape Shape, bool Lods)> pieces, bool lods)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists)
                return null;
            var shapes = string.Join(',', pieces.Select(p => $"{p.Shape.Positions.Length}:{p.Shape.Indices.Length}:{(p.Lods ? 1 : 0)}"));
            var text = $"{CacheVersion}|{Path.GetFullPath(file).ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{key}|{lods}|{shapes}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
            return Path.Combine(ContentPath.UserData, "MeshCache", hash + ".bin");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void Write(string path, List<(uint[] Remap, int Unique, uint[] Indices, Detail Detail)> pieces)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(CacheVersion);
                w.Write(pieces.Count);
                foreach (var (remap, unique, indices, detail) in pieces)
                {
                    w.Write(remap.Length);
                    w.Write(unique);
                    foreach (var r in remap)
                        w.Write(r);
                    w.Write(indices.Length);
                    foreach (var i in indices)
                        w.Write(i);
                    w.Write(detail.Levels.Length);
                    for (var k = 0; k < detail.Levels.Length; k++)
                    {
                        w.Write(detail.Levels[k].First);
                        w.Write(detail.Levels[k].Count);
                        w.Write(detail.Errors[k]);
                    }
                }
            }

            File.Move(temp, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Vehicles: mesh cache {path} not written: {e.Message}");
        }
    }

    private static List<(ModelFile.Shape, Detail)>? TryRead(string path, IReadOnlyList<(ModelFile.Shape Shape, bool Lods)> pieces)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var r = new BinaryReader(File.OpenRead(path));
            if (r.ReadInt32() != CacheVersion || r.ReadInt32() != pieces.Count)
                return null;
            var done = new List<(ModelFile.Shape, Detail)>(pieces.Count);
            foreach (var (shape, _) in pieces)
            {
                if (r.ReadInt32() != shape.Positions.Length)
                    return null;
                var unique = r.ReadInt32();
                var remap = new uint[shape.Positions.Length];
                for (var i = 0; i < remap.Length; i++)
                    remap[i] = r.ReadUInt32();
                var indices = new uint[r.ReadInt32()];
                for (var i = 0; i < indices.Length; i++)
                    indices[i] = r.ReadUInt32();
                var levels = new (int, int)[r.ReadInt32()];
                var errors = new float[levels.Length];
                for (var k = 0; k < levels.Length; k++)
                    (levels[k], errors[k]) = ((r.ReadInt32(), r.ReadInt32()), r.ReadSingle());
                if (levels.Length == 0 || unique > remap.Length || levels.Any(l => l.Item1 < 0 || l.Item2 < 0 || l.Item1 + l.Item2 > indices.Length)
                    || indices.Any(i => i >= unique))
                    return null;
                done.Add((Apply(shape, remap, unique, indices), new Detail(levels, errors)));
            }

            return done;
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or UnauthorizedAccessException)
        {
            Log.Warn($"Vehicles: mesh cache {path} unreadable ({e.Message}); worked out again");
            return null;
        }
    }
}
