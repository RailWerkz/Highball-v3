using System.Runtime.InteropServices;
using Highball.Editor;
using RailWerkz.Core.Logging;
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

/// The downloaded tiles' OpenStreetMap track (each tile's Track.bin, its ways cut to it exactly as OpenStreetMap has them), drawn on
/// the ground in 3D to lay track along: each way a ribbon draped over the terrain, looking as the Tiles window's Track legend shows its
/// kind (main and branch lines dark with white dashes, service track lighter and thinner, disused faint and dashed). A tile's ribbons
/// are built on a worker thread, and again whenever its heights change (its 1 m heights loading or going).
public sealed class TrackGuides : IDisposable
{
    /// How far apart the ribbon's draped points are at most, metres.
    private const float Step = 4f;

    /// Each look's half width, metres: main, branch, service, disused (guide.frag's kinds).
    private static readonly float[] HalfWidths = [1f, 1f, 0.7f, 0.7f];

    /// Which look each of the Tiles window's track kinds takes: main lines, branch lines, industrial, yards, sidings, disused.
    private static readonly int[] LookOf = [0, 1, 2, 2, 2, 3];

    private sealed class Guide
    {
        public Mesh? Mesh;
        public float3 Origin;
        public float Low, High;
        /// Its lines' middles, draped (metres from the tile's south-west corner, x east, z south), for snapping to.
        public List<float3[]> Lines = [];
        public int HeightsVersion = -1;
        public Task<(GuideVertex[] Vertices, uint[] Indices, float Low, float High, List<float3[]> Lines)?>? Building;
    }

    private readonly Dictionary<Tile, Guide> _guides = [];

    /// Once a frame, on the main thread: new tiles' guides started, changed ones started again, finished ones taken in, gone ones
    /// let go.
    public void Update(TerrainSource source)
    {
        var held = source.TilesHeld;
        foreach (var gone in _guides.Keys.Where(k => !held.ContainsKey(k)).ToList())
        {
            _guides[gone].Mesh?.Dispose();
            _guides.Remove(gone);
        }

        foreach (var (id, tile) in held)
        {
            if (!_guides.TryGetValue(id, out var guide))
                _guides[id] = guide = new Guide { Origin = new float3((float)(id.I * Tiles.Size), 0f, (float)(-id.J * Tiles.Size)) };

            if (guide.Building is { IsCompleted: true } building)
            {
                guide.Building = null;
                if (building.IsCompletedSuccessfully && building.Result is { } built)
                {
                    guide.Mesh?.Dispose();
                    guide.Mesh = built.Vertices.Length > 0 ? Mesh.Create<GuideVertex>(built.Vertices, GuideVertex.Layout, built.Indices, later: true) : null;
                    (guide.Low, guide.High, guide.Lines) = (built.Low, built.High, built.Lines);
                }
                else if (building.Exception is { } e)
                    Log.Warn($"Track guides {TileFiles.NameOf(Route(source, id))}: {e.GetBaseException().Message}");
            }

            var version = tile.HeightsVersion;
            if (guide.Building is null && guide.HeightsVersion != version)
            {
                guide.HeightsVersion = version;
                var folder = TileFiles.FolderOf(Route(source, id));
                guide.Building = Task.Run(() => Build(source, id, folder));
            }
        }
    }

    private static Tile Route(TerrainSource source, Tile local) => new(local.I + source.Origin.I, local.J + source.Origin.J);

    /// A tile's ribbons: its Track.bin's ways, in metres from its south-west corner (x east, z south), draped on the ground.
    private static (GuideVertex[] Vertices, uint[] Indices, float Low, float High, List<float3[]> Lines)? Build(TerrainSource source, Tile id, string folder)
    {
        var path = Path.Combine(folder, "Track.bin");
        if (!File.Exists(path))
            return null;
        var ways = new List<(byte Kind, float[] Points)>();
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (!r.ReadBytes(4).AsSpan().SequenceEqual("HBW1"u8))
                throw new InvalidDataException("not a ways file");
            var count = r.ReadInt32();
            for (var w = 0; w < count; w++)
            {
                r.ReadInt64();
                var kind = r.ReadByte();
                var points = new float[r.ReadInt32() * 2];
                for (var k = 0; k < points.Length; k++)
                    points[k] = r.ReadSingle();
                ways.Add((kind, points));
            }
        }

        var (x0, z0) = (id.I * Tiles.Size, -id.J * Tiles.Size);
        var vertices = new List<GuideVertex>();
        var indices = new List<uint>();
        var lines = new List<float3[]>();
        var (low, high) = (float.MaxValue, float.MinValue);
        foreach (var (kind, points) in ways)
        {
            var look = LookOf[Math.Min(kind, (byte)(LookOf.Length - 1))];
            var half = HalfWidths[look];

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
            lines.Add([.. line.Select(p => new float3(p.X, source.HeightAt(x0 + p.X, z0 + p.Z), p.Z))]);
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
                    var h = source.HeightAt(x0 + vx, z0 + vz);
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

        return ([.. vertices], [.. indices], low, high, lines);
    }

    /// The nearest point on any guide's middle to a place on the ground (world metres, x east, z south), within reach metres of it
    /// across the ground: where it is (the guide's own height there), or null if none's that close.
    public (double X, double Y, double Z)? Nearest(double x, double z, double reach)
    {
        (double X, double Y, double Z)? best = null;
        var bestDistance = reach * reach;
        foreach (var guide in _guides.Values)
        {
            // (Only tiles the reach could get into.)
            var (ox, oz) = (guide.Origin.X, guide.Origin.Z);
            if (x < ox - reach || x > ox + Tiles.Size + reach || z > oz + reach || z < oz - Tiles.Size - reach)
                continue;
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
                    if (distance >= bestDistance)
                        continue;
                    bestDistance = distance;
                    best = (ox + cx, a.Y + (b.Y - a.Y) * t, oz + cz);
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
