using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using RailWerkz.Core.IO;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct GuideVertex(float3 position, float3 pattern)
{
    public float3 Position = position;
    /// How far along its line it is (metres), which side of the line (-1 to 1), and its kind (guide.frag's look).
    public float3 Pattern = pattern;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12)];
}

/// The downloaded tiles' OpenStreetMap track drawn on the ground in 3D to lay track along: each way a ribbon draped over the terrain,
/// looking as the Tiles window's Track legend shows its kind (main and branch lines dark with white dashes, service track lighter and
/// thinner, disused faint and dashed).
///
/// Baked when a tile's downloaded (Bake, into its Guides.bin): the ribbons draped on the tile's own heights, ready for the GPU. In 3D
/// a tile's guides are read on the tile streamer's workers once its terrain's in, and let go with it; snapping looks only at the tiles
/// round the point. The editor bakes a tile's again as its ground's shaped or track's laid over them (Cut, Replace): draped on the
/// ground as it now is, gone where track's been laid on them.
/// The roads' guides are the same (a TrackGuides of their own: RoadGuides.bin, baked from Roads.bin, roads), each road kind its own look.
public sealed class TrackGuides(string fileName = "Guides.bin") : IDisposable
{
    /// How far apart the ribbon's draped points are at most, metres.
    private const float Step = 4f;

    /// Each look's half width, metres: main, branch, service, disused (guide.frag's kinds); then the roads': highways, major roads,
    /// collectors, local streets, service roads; then the utility lines' (UtilityTile.LineLook: transmission, 40 kV, distribution,
    /// telephone) and their poles' markers (UtilityTile.MarkerLook: the same, then lamps).
    private static readonly float[] HalfWidths = [1f, 1f, 0.7f, 0.7f, 3f, 2.4f, 2f, 1.6f, 1.1f, 0.45f, 0.45f, 0.45f, 0.45f, 1.2f, 1.2f, 1.2f, 1.2f, 1.2f];

    /// The first of the roads' looks (a road's kind added).
    private const int RoadLook = 4;

    /// Which look each of the Tiles window's track kinds takes: main lines, branch lines, industrial, yards, sidings, disused.
    private static readonly int[] LookOf = [0, 1, 2, 2, 2, 3];

    /// The guides' meshes taken in a frame at most, so a burst of tiles arriving doesn't stall it.
    private const int MeshesPerFrame = 24;

    /// The streamer's band for guides: after the terrain's coarse heights.
    public const int Band = 2;

    /// A tile's guides, baked: ribbon vertices and indices (metres from its south-west corner, x east, z south), its lowest and highest
    /// point, and its lines' middles (for snapping to).
    public sealed record Baked(GuideVertex[] Vertices, uint[] Indices, float Low, float High, List<float3[]> Lines);

    private sealed class Guide
    {
        public Mesh? Mesh;
        public float3 Origin;
        public float Low, High;
        public List<float3[]> Lines = [];
        public List<float3> Junctions = [];
        public bool Loaded;
    }

    private readonly Dictionary<Tile, Guide> _guides = [];
    private readonly ConcurrentQueue<(Tile Tile, Baked? Baked)> _read = new();
    private int _version = -1;

    /// Once a frame, on the main thread: guides asked for the tiles whose terrain is in (read on the streamer), those read taken in (a
    /// few a frame), those of tiles let go let go.
    public void Update(TerrainSource source)
    {
        // (Which tiles have guides looked at again only when the tiles held change.)
        if (source.TilesVersion != _version)
        {
            _version = source.TilesVersion;
            var held = source.TilesHeld;
            foreach (var gone in _guides.Keys.Where(k => !held.ContainsKey(k)).ToList())
            {
                _guides[gone].Mesh?.Dispose();
                _guides.Remove(gone);
            }

            foreach (var id in held.Keys)
            {
                if (_guides.ContainsKey(id))
                    continue;
                _guides[id] = new Guide { Origin = new float3((float)(id.I * Tiles.Size), 0f, (float)(-id.J * Tiles.Size)) };
                var path = Path.Combine(TileFiles.FolderOf(source.Route(id)), fileName);
                var tile = id;
                source.Streamer.Enqueue(source.Route(tile), Band, () =>
                {
                    try
                    {
                        _read.Enqueue((tile, File.Exists(path) ? Read(path) : null));
                    }
                    catch (Exception e)
                    {
                        RailWerkz.Core.Logging.Log.Warn($"Guides {fileName} {TileFiles.NameOf(source.Route(tile))}: {e.Message}");
                        _read.Enqueue((tile, null));
                    }
                });
            }
        }

        for (var n = 0; n < MeshesPerFrame && _read.TryDequeue(out var done); n++)
        {
            if (!_guides.TryGetValue(done.Tile, out var guide) || guide.Loaded)
                continue;
            guide.Loaded = true;
            if (done.Baked is not { } baked)
                continue;
            guide.Mesh = baked.Vertices.Length > 0 ? Mesh.Create<GuideVertex>(baked.Vertices, GuideVertex.Layout, baked.Indices, later: true) : null;
            (guide.Low, guide.High, guide.Lines, guide.Junctions) = (baked.Low, baked.High, baked.Lines, JunctionsOf(baked.Lines));
        }
    }

    /// A tile's guides taken as baked now (the editor's, as the ground under them changes), in place of what it had, if it's held.
    public void Replace(Tile id, Baked baked)
    {
        if (!_guides.TryGetValue(id, out var guide))
            return;
        guide.Mesh?.Dispose();
        guide.Mesh = baked.Vertices.Length > 0 ? Mesh.Create<GuideVertex>(baked.Vertices, GuideVertex.Layout, baked.Indices, later: true) : null;
        (guide.Low, guide.High, guide.Lines, guide.Junctions, guide.Loaded) = (baked.Low, baked.High, baked.Lines, JunctionsOf(baked.Lines), true);
    }

    /// Where three or more of a tile's lines meet (an intersection of the roads they guide along): each place (to a quarter metre) lines
    /// pass through or end at, a line through it two of its arms and one ending there one, with three arms or more.
    private static List<float3> JunctionsOf(List<float3[]> lines)
    {
        var arms = new Dictionary<(int, int), (int Count, float3 At)>();
        foreach (var line in lines)
            for (var k = 0; k < line.Length; k++)
            {
                var key = ((int)MathF.Round(line[k].X * 4f), (int)MathF.Round(line[k].Z * 4f));
                var count = k == 0 || k == line.Length - 1 ? 1 : 2;
                arms[key] = arms.TryGetValue(key, out var known) ? (known.Count + count, known.At) : (count, line[k]);
            }

        return [.. arms.Values.Where(a => a.Count >= 3).Select(a => a.At)];
    }

    /// The guides' junctions (JunctionsOf) within reach metres of a place on the ground (world metres, x east, z south), across the
    /// ground: where each is (its guide's height there). Only the tiles the reach gets into.
    public List<(double X, double Y, double Z)> JunctionsNear(double x, double z, double reach)
    {
        var near = new List<(double X, double Y, double Z)>();
        var size = Tiles.Size;
        for (var j = (int)Math.Floor((-z - reach) / size); j <= (int)Math.Floor((-z + reach) / size); j++)
            for (var i = (int)Math.Floor((x - reach) / size); i <= (int)Math.Floor((x + reach) / size); i++)
            {
                if (!_guides.TryGetValue(new Tile(i, j), out var guide))
                    continue;
                foreach (var p in guide.Junctions)
                {
                    var (px, pz) = ((double)guide.Origin.X + p.X, (double)guide.Origin.Z + p.Z);
                    if ((px - x) * (px - x) + (pz - z) * (pz - z) <= reach * reach)
                        near.Add((px, p.Y, pz));
                }
            }

        return near;
    }

    /// Ways with the stretches nearer laid track than covered taken out (distance: how far a place, in metres from the tile's south-west
    /// corner, x east, z south, is from laid track), looked at every metre along them; what's left of each way as ways of their own,
    /// their points where they were and where a covered stretch starts or ends; and of those, only the ones that get at least keep
    /// from laid track somewhere (a stretch that stays nearer runs along it, just off it, not away from it).
    public static List<TileWay> Cut(List<TileWay> ways, Func<float, float, float> distance, float covered, float keep)
    {
        bool Covered(float x, float z, ref float furthest)
        {
            var d = distance(x, z);
            if (d >= covered)
                furthest = MathF.Max(furthest, d);
            return d < covered;
        }

        var cut = new List<TileWay>();
        foreach (var way in ways)
        {
            var points = way.Points;
            var run = new List<float>();
            var furthest = 0f;
            void End()
            {
                if (run.Count >= 4 && furthest >= keep)
                    cut.Add(way with { Points = [.. run] });
                run.Clear();
                furthest = 0f;
            }

            for (var k = 0; k + 1 < points.Length; k += 2)
            {
                var (bx, by) = (points[k], points[k + 1]);
                if (k == 0)
                {
                    if (!Covered(bx, -by, ref furthest))
                        run.AddRange([bx, by]);
                    continue;
                }

                var (ax, ay) = (points[k - 2], points[k - 1]);
                var steps = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay))));
                var was = run.Count > 0;
                var last = (X: ax, Y: ay);
                for (var s = 1; s <= steps; s++)
                {
                    var (x, y) = (ax + (bx - ax) * s / steps, ay + (by - ay) * s / steps);
                    var hidden = Covered(x, -y, ref furthest);
                    if (hidden && was)
                    {
                        // (Ended at the last place it showed.)
                        if (run[^2] != last.X || run[^1] != last.Y)
                            run.AddRange([last.X, last.Y]);
                        End();
                    }
                    else if (!hidden && (!was || s == steps))
                        run.AddRange([x, y]);
                    (was, last) = (!hidden, (x, y));
                }
            }

            End();
        }

        return cut;
    }

    /// A tile's ribbons from its ways (metres from its south-west corner, y north), draped on its heights (heightAt: metres from its
    /// south-west corner, x east, z south).
    public static Baked Bake(List<TileWay> ways, Func<float, float, float> heightAt, bool roads = false) =>
        Bake([.. ways.Select(way => (way, roads ? RoadLook + Math.Min((int)way.Kind, 4) : LookOf[Math.Min(way.Kind, (byte)(LookOf.Length - 1))]))], heightAt);

    /// Ribbons from ways each with its own look (guide.frag's), as Bake.
    public static Baked Bake(List<(TileWay Way, int Look)> ways, Func<float, float, float> heightAt)
    {
        var vertices = new List<GuideVertex>();
        var indices = new List<uint>();
        var lines = new List<float3[]>();
        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var (way, look) in ways)
        {
            var half = HalfWidths[look];
            var points = way.Points;

            // (Its points, closer together where they're far apart, so it lies on the ground between them; z south.)
            var line = new List<(float X, float Z)>();
            for (var k = 0; k + 1 < points.Length; k += 2)
            {
                var (x, z) = (points[k], -points[k + 1]);
                if (line.Count > 0)
                {
                    var (px, pz) = line[^1];
                    var steps = (int)MathF.Ceiling(MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) / Step);
                    for (var s = 1; s < steps; s++)
                        line.Add((px + (x - px) * s / steps, pz + (z - pz) * s / steps));
                }

                line.Add((x, z));
            }

            if (line.Count < 2)
                continue;
            lines.Add([.. line.Select(p => new float3(p.X, heightAt(p.X, p.Z), p.Z))]);
            var first = (uint)vertices.Count;
            var along = 0f;
            for (var k = 0; k < line.Count; k++)
            {
                var (x, z) = line[k];
                if (k > 0)
                    along += MathF.Sqrt((x - line[k - 1].X) * (x - line[k - 1].X) + (z - line[k - 1].Z) * (z - line[k - 1].Z));
                // (Square across the average of the two pieces it joins.)
                var (ax, az) = line[Math.Max(k - 1, 0)];
                var (bx, bz) = line[Math.Min(k + 1, line.Count - 1)];
                var (dx, dz) = (bx - ax, bz - az);
                var length = MathF.Max(MathF.Sqrt(dx * dx + dz * dz), 1e-4f);
                var (sx, sz) = (-dz / length * half, dx / length * half);
                foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
                {
                    var (vx, vz) = (x + sx * side, z + sz * side);
                    var h = heightAt(vx, vz);
                    (low, high) = (MathF.Min(low, h), MathF.Max(high, h));
                    vertices.Add(new GuideVertex(new float3(vx, h, vz), new float3(along, side, look)));
                }

                if (k > 0)
                {
                    var i = first + (uint)(k - 1) * 2;
                    indices.AddRange([i, i + 2, i + 1, i + 1, i + 2, i + 3]);
                }
            }
        }

        return new Baked([.. vertices], [.. indices], low, high, lines);
    }

    /// Guides.bin, deflated: "HBG1", lowest, highest, the vertices, the indices, and the lines' middles.
    public static void Write(string path, Baked baked)
    {
        using var w = Files.CreateDeflated(path, "HBG1"u8);
        w.Write(baked.Vertices.Length > 0 ? baked.Low : 0f);
        w.Write(baked.Vertices.Length > 0 ? baked.High : 0f);
        w.Write(baked.Vertices.Length);
        w.Write(MemoryMarshal.AsBytes(baked.Vertices.AsSpan()));
        w.Write(baked.Indices.Length);
        w.Write(MemoryMarshal.AsBytes(baked.Indices.AsSpan()));
        w.Write(baked.Lines.Count);
        foreach (var line in baked.Lines)
        {
            w.Write(line.Length);
            w.Write(MemoryMarshal.AsBytes(line.AsSpan()));
        }
    }

    private static Baked Read(string path)
    {
        using var r = Files.OpenDeflated(path, "HBG1"u8);
        var (low, high) = (r.ReadSingle(), r.ReadSingle());
        var vertices = new GuideVertex[r.ReadInt32()];
        r.ReadExactly(vertices.AsSpan());
        var indices = new uint[r.ReadInt32()];
        r.ReadExactly(indices.AsSpan());
        var lines = new List<float3[]>(r.ReadInt32());
        for (var k = lines.Capacity; k > 0; k--)
        {
            var line = new float3[r.ReadInt32()];
            r.ReadExactly(line.AsSpan());
            lines.Add(line);
        }

        return new Baked(vertices, indices, low, high, lines);
    }

    /// The nearest point on any guide's middle to a place on the ground (world metres, x east, z south), within reach metres of it
    /// across the ground: where it is (the guide's own height there), or null if none's that close. Only the tiles the reach gets into.
    public (double X, double Y, double Z)? Nearest(double x, double z, double reach) => NearestLine(x, z, reach) is { } n ? n.At : null;

    /// The same, and the way the guide runs there (along the ground, either way along it).
    public ((double X, double Y, double Z) At, (double X, double Z) Way)? NearestLine(double x, double z, double reach)
    {
        ((double X, double Y, double Z) At, (double X, double Z) Way)? best = null;
        var bestDistance = reach * reach;
        var size = Tiles.Size;
        var (i0, i1) = ((int)Math.Floor((x - reach) / size), (int)Math.Floor((x + reach) / size));
        var (j0, j1) = ((int)Math.Floor((-z - reach) / size), (int)Math.Floor((-z + reach) / size));
        for (var j = j0; j <= j1; j++)
            for (var i = i0; i <= i1; i++)
            {
                if (!_guides.TryGetValue(new Tile(i, j), out var guide))
                    continue;
                var (ox, oz) = (guide.Origin.X, guide.Origin.Z);
                var (px, pz) = (x - ox, z - oz);
                foreach (var line in guide.Lines)
                    for (var k = 0; k + 1 < line.Length; k++)
                    {
                        var (a, b) = (line[k], line[k + 1]);
                        var (dx, dz) = ((double)b.X - a.X, (double)b.Z - a.Z);
                        var length = dx * dx + dz * dz;
                        var t = length > 0.0 ? Math.Clamp(((px - a.X) * dx + (pz - a.Z) * dz) / length, 0.0, 1.0) : 0.0;
                        var (cx, cz) = (a.X + dx * t, a.Z + dz * t);
                        var distance = (cx - px) * (cx - px) + (cz - pz) * (cz - pz);
                        if (distance >= bestDistance || length <= 0.0)
                            continue;
                        bestDistance = distance;
                        var root = Math.Sqrt(length);
                        best = ((ox + cx, a.Y + (b.Y - a.Y) * t, oz + cz), (dx / root, dz / root));
                    }
            }

        return best;
    }

    /// Draws the guides in view. The pipeline's bound; push writes each tile's origin relative to the camera.
    public void Draw(Brutal.VulkanApi.CommandBuffer cmd, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var guide in _guides.Values)
        {
            if (guide.Mesh is not { } mesh)
                continue;
            var offset = new float3((float)(guide.Origin.X - cx), (float)-cy, (float)(guide.Origin.Z - cz));
            var centre = offset + new float3((float)Tiles.Size * 0.5f, (guide.Low + guide.High) * 0.5f, (float)-Tiles.Size * 0.5f);
            if (!view.Sees(centre, (float)Tiles.Size * 0.75f + (guide.High - guide.Low)))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var guide in _guides.Values)
            guide.Mesh?.Dispose();
        _guides.Clear();
    }
}
