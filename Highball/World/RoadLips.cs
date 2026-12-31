using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A stretch of an asphalt surface's edge with no curb, a couple of metres long at most: its ends (route metres, on the edge as it's drawn),
/// the way off the road at each, its surface's texture place at each and how that goes on a metre off the road, and its material.
public readonly record struct LipPiece(double3 A, double3 B, (double X, double Z) OutA, (double X, double Z) OutB, float2 UvA, float2 UvB, float2 UvOutA, float2 UvOutB, float2 Material)
{
    /// The longest a piece is made.
    public const double Longest = 2.0;

    /// The pieces filed by the cell of the ground they're in (RoadLips.Cell).
    public static Dictionary<(int I, int J), LipPiece[]> Filed(List<LipPiece> pieces) =>
        pieces.GroupBy(p => ((int)Math.Floor((p.A.X + p.B.X) * 0.5 / RoadLips.Cell), (int)Math.Floor((p.A.Z + p.B.Z) * 0.5 / RoadLips.Cell))).ToDictionary(g => g.Key, g => g.ToArray());

    /// An edge from one place to another added in pieces no longer than Longest: uv its texture's place anywhere on or off it.
    public static void Add(List<LipPiece> to, double3 a, double3 b, (double X, double Z) outA, (double X, double Z) outB, Func<double3, float2> uv, float2 material)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)) / Longest - 1e-6));
        (double3 At, (double X, double Z) Out, float2 Uv, float2 UvOut) Point(int k)
        {
            var t = (double)k / steps;
            var at = a + (b - a) * t;
            var (x, z) = (outA.X + (outB.X - outA.X) * t, outA.Z + (outB.Z - outA.Z) * t);
            var length = Math.Max(Math.Sqrt(x * x + z * z), 1e-9);
            (x, z) = (x / length, z / length);
            var place = uv(at);
            return (at, (x, z), place, uv(new double3(at.X + x, at.Y, at.Z + z)) - place);
        }

        for (var k = 0; k < steps; k++)
        {
            var (p, q) = (Point(k), Point(k + 1));
            to.Add(new LipPiece(p.At, q.At, p.Out, q.Out, p.Uv, q.Uv, p.UvOut, q.UvOut, material));
        }
    }
}

/// The broken edges of asphalt with no curb (roads, junctions, lots, crossings): past the edge as it's drawn from afar, the asphalt's own
/// ragged lip, chipped and bitten into, its broken face down into the ground; and loose gravel heaped against it. Nothing where the ground
/// isn't up by the edge (a bridge's deck, the approach to track).
///
/// Built only round the camera (Reach), off the main thread, a Cell of the ground at a time, from the edges the roads' and the crossings'
/// tiles leave (LipPiece) and the ground as it lies: a cell's built again when either's changed. How ragged it is anywhere is by where it is
/// alone, so pieces, tiles and cells meet without a step.
public sealed class RoadLips : IDisposable
{
    /// A cell's side; how near the camera a cell's edge has to be to be built, and how far before it's let go (metres).
    public const double Cell = 64.0;
    private const double Reach = 130.0, Release = 170.0;

    /// How many cells built are looked at again each frame for the ground's having changed, and the most built at once.
    private const int LooksAFrame = 3, MostAtOnce = 8;

    /// How far off the road the ground's read for the lip and the gravel, and the furthest under the edge it can be (metres).
    private const double Near = 0.25, Far = 1.1, GroundLeast = 0.45;

    private readonly record struct Key(bool Crossing, Tile Tile, int I, int J);

    private sealed class Held
    {
        public required LipPiece[] Pieces;
        public int Ground;
        public Mesh? Mesh;
        public (double X, double Y, double Z) Corner;
    }

    private readonly Dictionary<Key, Held> _cells = [];
    private readonly List<Key> _round = [];
    private int _next;
    private Task<List<(Key Key, LipPiece[] Pieces, int Ground, TrackVertex[] Vertices, uint[] Indices)>>? _work;

    private static (double X, double Z) CornerOf(Key key) => (key.I * Cell, key.J * Cell);

    /// How far a cell is from a place (0 in it).
    private static double Off(int i, int j, double x, double z)
    {
        var (dx, dz) = (Math.Max(Math.Max(i * Cell - x, x - (i + 1) * Cell), 0.0), Math.Max(Math.Max(j * Cell - z, z - (j + 1) * Cell), 0.0));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    /// Once a frame: the cells round the camera (route metres) kept as the roads, the crossings and the ground are.
    public void Update(TerrainSource source, double cx, double cz, Dictionary<Tile, Dictionary<(int I, int J), LipPiece[]>> roads,
        Dictionary<Tile, Dictionary<(int I, int J), LipPiece[]>> crossings)
    {
        if (_work is { IsCompleted: true } work)
        {
            _work = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (key, pieces, ground, vertices, indices) in work.Result)
                {
                    if (_cells.TryGetValue(key, out var was))
                        was.Mesh?.Dispose();
                    else
                        _round.Add(key);
                    _cells[key] = new Held
                    {
                        Pieces = pieces, Ground = ground,
                        Mesh = indices.Length == 0 ? null : Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, indices, later: true, name: "track.lips"),
                    };
                }
            else
                RailWerkz.Core.Logging.Log.Warn($"Road edges: {work.Exception?.GetBaseException()}");
        }

        Dictionary<(int I, int J), LipPiece[]>? Filed(Key key) => (key.Crossing ? crossings : roads).GetValueOrDefault(key.Tile);
        for (var k = _round.Count - 1; k >= 0; k--)
        {
            var key = _round[k];
            if (Off(key.I, key.J, cx, cz) <= Release && Filed(key)?.ContainsKey((key.I, key.J)) == true)
                continue;
            _cells[key].Mesh?.Dispose();
            _cells.Remove(key);
            _round.RemoveAt(k);
        }

        if (_work is not null)
            return;

        // (Those not built, or whose edges have changed, the nearest first; then a few of the rest for their ground.)
        var due = new List<(double Off, Key Key, LipPiece[] Pieces)>();
        var (i0, i1) = ((int)Math.Floor((cx - Reach) / Cell), (int)Math.Floor((cx + Reach) / Cell));
        var (j0, j1) = ((int)Math.Floor((cz - Reach) / Cell), (int)Math.Floor((cz + Reach) / Cell));
        var under = Tiles.Under((cx, cz));
        foreach (var crossing in (ReadOnlySpan<bool>)[false, true])
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    var tile = new Tile(under.I + di, under.J + dj);
                    if ((crossing ? crossings : roads).GetValueOrDefault(tile) is not { } filed)
                        continue;
                    for (var j = j0; j <= j1; j++)
                        for (var i = i0; i <= i1; i++)
                            if (Off(i, j, cx, cz) is var off && off <= Reach && filed.TryGetValue((i, j), out var pieces) &&
                                new Key(crossing, tile, i, j) is var key && !(_cells.TryGetValue(key, out var held) && ReferenceEquals(held.Pieces, pieces)))
                                due.Add((off, key, pieces));
                }

        due.Sort((a, b) => a.Off.CompareTo(b.Off));
        var batch = new List<(Key Key, LipPiece[] Pieces, int Ground, float[] Heights)>();
        foreach (var (_, key, pieces) in due)
        {
            if (batch.Count == MostAtOnce)
                break;
            if (GroundBy(source, pieces) is var (heights, ground))
                batch.Add((key, pieces, ground, heights));
        }

        for (var k = 0; k < Math.Min(LooksAFrame, _round.Count) && batch.Count < MostAtOnce; k++)
        {
            _next = (_next + 1) % _round.Count;
            var (key, held) = (_round[_next], _cells[_round[_next]]);
            if (GroundBy(source, held.Pieces) is var (heights, ground) && ground != held.Ground && batch.All(b => b.Key != key))
                batch.Add((key, held.Pieces, ground, heights));
        }

        if (batch.Count > 0)
            _work = Task.Run(() =>
            {
                using var working = Workers.Pool("Road meshes").Begin();
                return batch.Select(c =>
                {
                    var (vertices, indices) = Build(CornerOf(c.Key), c.Pieces, c.Heights);
                    return (c.Key, c.Pieces, c.Ground, vertices, indices);
                }).ToList();
            });
    }

    /// The ground by each piece as it lies (at each end, Near off the road and Far off it), and a number for it all to the half centimetre;
    /// null where it isn't in yet.
    private static (float[] Heights, int Stamp)? GroundBy(TerrainSource source, LipPiece[] pieces)
    {
        var heights = new float[pieces.Length * 4];
        var stamp = new HashCode();
        for (var k = 0; k < pieces.Length; k++)
        {
            var p = pieces[k];
            for (var c = 0; c < 4; c++)
            {
                var (at, way, off) = (c < 2 ? p.A : p.B, c < 2 ? p.OutA : p.OutB, c % 2 == 0 ? Near : Far);
                var (x, z) = source.FromRoute((at.X + way.X * off, at.Z + way.Z * off));
                if (!source.TryHeightAt(x, z, out var height))
                    return null;
                heights[k * 4 + c] = height;
                stamp.Add((int)MathF.Round(height * 200f));
            }
        }

        return (heights, stamp.ToHashCode());
    }

    // --- The shape. ---

    /// How far past the edge as it's drawn the asphalt goes on at a place (its edge's, route metres): wandering, in chips a hand to a foot
    /// across, bitten back here and there. A new road's hardly at all.
    private static double Wide(double x, double z, bool fresh)
    {
        if (fresh)
            return 0.02 + 0.03 * Vegetation.ValueNoise(x / 2.6, z / 2.6, 301);
        var wide = 0.06 + 0.15 * Vegetation.ValueNoise(x / 2.6, z / 2.6, 301);
        wide += (Chip(x, z, 0.24, 302) - 0.5) * 0.11;
        if (Chip(x, z, 0.75, 303) is var bite && bite < 0.2)
            wide -= 0.05 + 0.4 * bite;
        return Math.Clamp(wide, 0.01, 0.30);
    }

    /// The number (0 to 1) of the chip a place is in: the ground broken into pieces about so far across.
    private static double Chip(double x, double z, double size, int salt)
    {
        var (gx, gz) = (x / size, z / size);
        var (ix, iz) = ((long)Math.Floor(gx), (long)Math.Floor(gz));
        var (least, found) = (double.MaxValue, 0u);
        for (var dz = -1L; dz <= 1; dz++)
            for (var dx = -1L; dx <= 1; dx++)
            {
                var h = Vegetation.Hash(ix + dx, iz + dz, salt);
                var (px, pz) = (ix + dx + (h & 0xFF) / 255.0 - gx, iz + dz + (h >> 8 & 0xFF) / 255.0 - gz);
                if (px * px + pz * pz < least)
                    (least, found) = (px * px + pz * pz, h);
            }

        return (found >> 16 & 0xFFFF) / 65535.0;
    }

    /// How closely the lip's outline is followed, and how far off it a point's left out (metres); how deep its broken face goes; how far the
    /// surface falls toward its outline; the gravel's points along it.
    private const double Follow = 0.06, Slack = 0.012, Deep = 0.4, Droop = 0.05, GravelStep = 0.4;

    /// What marks them on their material's code (track.frag's vToe on a road): the lip's broken face; and the gravel, from against the lip to
    /// its foot, where it's scattered.
    private const float Broken = 0.43f, GravelIn = 0.02f, GravelOut = 0.36f;

    private static (TrackVertex[] Vertices, uint[] Indices) Build((double X, double Z) corner, LipPiece[] pieces, float[] heights)
    {
        var b = new MeshBuilder(corner);
        var gravel = new float2[4];
        for (var c = 0; c < 4; c++)
            gravel[c] = new float2(Crossings.RoadCode("Gravel") + GravelIn + (GravelOut - GravelIn) * (c == 0 ? 0f : c == 1 ? 0.45f : c == 2 ? 0.8f : 1f), 0.5f);
        var outline = new List<(double T, double Wide)>();
        var kept = new List<(double T, double Wide)>();
        for (var k = 0; k < pieces.Length; k++)
        {
            var p = pieces[k];
            var along = Math.Sqrt((p.B.X - p.A.X) * (p.B.X - p.A.X) + (p.B.Z - p.A.Z) * (p.B.Z - p.A.Z));
            if (along < 1e-3)
                continue;
            var (nearA, farA, nearB, farB) = (heights[k * 4], heights[k * 4 + 1], heights[k * 4 + 2], heights[k * 4 + 3]);
            // (Less and less of it as the ground falls away from the edge, so it ends in nothing.)
            var (upA, upB) = (Up(p.A.Y - nearA), Up(p.B.Y - nearB));
            if (upA <= 0.0 && upB <= 0.0)
                continue;
            static double Up(double under) => 1.0 - Vegetation.Smooth(0.2f, (float)GroundLeast, (float)under);

            double3 Edge(double t) => p.A + (p.B - p.A) * t;
            (double X, double Z) Out(double t) => (p.OutA.X + (p.OutB.X - p.OutA.X) * t, p.OutA.Z + (p.OutB.Z - p.OutA.Z) * t);
            float2 Uv(double t, double off) => p.UvA + (p.UvB - p.UvA) * (float)t + (p.UvOutA + (p.UvOutB - p.UvOutA) * (float)t) * (float)off;
            double3 At(double t, double off, double down)
            {
                var (e, o) = (Edge(t), Out(t));
                return new double3(e.X + o.X * off, e.Y - down, e.Z + o.Z * off);
            }

            var fresh = (int)(p.Material.Y / 1000f) == (int)RoadCondition.New;
            // (The outline: read closely, then only the points it turns at kept.)
            outline.Clear();
            var steps = Math.Max(1, (int)Math.Ceiling(along / Follow));
            for (var i = 0; i <= steps; i++)
            {
                var at = Edge((double)i / steps);
                outline.Add(((double)i / steps, Wide(at.X, at.Z, fresh) * (upA + (upB - upA) * i / steps)));
            }

            kept.Clear();
            kept.Add(outline[0]);
            Keep(outline, 0, outline.Count - 1, kept);
            for (var i = 0; i + 1 < kept.Count; i++)
            {
                var ((t0, w0), (t1, w1)) = (kept[i], kept[i + 1]);
                b.Quad(At(t0, 0.0, 0.0), At(t1, 0.0, 0.0), At(t1, w1, w1 * Droop), At(t0, w0, w0 * Droop), MeshBuilder.Up,
                    Uv(t0, 0.0), Uv(t1, 0.0), Uv(t1, w1), Uv(t0, w0), Crossings.ByEdge(p.Material, 0.0));
                // (Its face leans out a little on its way down, more or less at each point.)
                double Foot(double t, double w) => Edge(t) is var e ? w + 0.02 + 0.06 * Chip(e.X, e.Z, 0.11, 304) : w;
                var (f0, f1) = (Foot(t0, w0), Foot(t1, w1));
                var out_ = Out((t0 + t1) * 0.5);
                b.Quad(At(t0, w0, w0 * Droop), At(t1, w1, w1 * Droop), At(t1, f1, Deep), At(t0, f0, Deep), new double3(out_.X, 0.3, out_.Z),
                    Uv(t0, w0), Uv(t1, w1), Uv(t1, w1 + Deep), Uv(t0, w0 + Deep), p.Material + new float2(Broken, 0f));
            }

            // (The gravel: heaped against the lip under its top, down to the ground some way out, its foot wandering.)
            var rows = Math.Max(1, (int)Math.Ceiling(along / GravelStep));
            Span<double3> last = stackalloc double3[4], now = stackalloc double3[4];
            for (var i = 0; i <= rows; i++)
            {
                var t = (double)i / rows;
                var e = Edge(t);
                var up = upA + (upB - upA) * t;
                var high = 0.02 + 0.045 * Vegetation.ValueNoise(e.X / 0.9, e.Z / 0.9, 305);
                // (Heaped up near the lip's top where the ground's well under it.)
                high = Math.Max(high, e.Y - nearA - (nearB - nearA) * t - 0.055);
                var foot = 0.05 + Math.Max(high - 0.065, 0.0) * 2.0 + (0.35 + 0.55 * Vegetation.ValueNoise(e.X / 1.7, e.Z / 1.7, 306)) * up;
                double Ground(double off) => (nearA + (nearB - nearA) * t) + ((farA + (farB - farA) * t) - (nearA + (nearB - nearA) * t)) * (off - Near) / (Far - Near);
                double3 On(double off, double up) => At(t, off, e.Y - Math.Min(Ground(off) + up, e.Y - 0.015));
                (now[0], now[1], now[2], now[3]) = (On(0.0, high), On(foot * 0.45, high * 0.9), On(foot * 0.8, high * 0.4), On(foot, 0.006));
                if (i > 0)
                    for (var c = 0; c < 3; c++)
                        b.Quad(last[c], now[c], now[c + 1], last[c + 1], MeshBuilder.Up, Flat(last[c]), Flat(now[c]), Flat(now[c + 1]), Flat(last[c + 1]), gravel[c], gravel[c + 1]);
                now.CopyTo(last);
            }
        }

        return b.Arrays();

        float2 Flat(double3 p) => new((float)(p.X - corner.X), (float)(p.Z - corner.Z));
    }

    /// The points between two of an outline's that it can't do without (none more than Slack off the line between those kept), and the second.
    private static void Keep(List<(double T, double Wide)> outline, int from, int to, List<(double T, double Wide)> kept)
    {
        var (most, at) = (Slack, -1);
        var (a, c) = (outline[from], outline[to]);
        for (var k = from + 1; k < to; k++)
            if (Math.Abs(outline[k].Wide - (a.Wide + (c.Wide - a.Wide) * (outline[k].T - a.T) / (c.T - a.T))) is var off && off > most)
                (most, at) = (off, k);
        if (at < 0)
        {
            kept.Add(c);
            return;
        }

        Keep(outline, from, at, kept);
        Keep(outline, at, to, kept);
    }

    // --- Drawing. ---

    /// Draws the cells built that are in view, with the track's pipeline and textures bound (push each cell's offset).
    public void Draw(CommandBuffer cmd, TerrainSource source, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (key, held) in _cells)
        {
            if (held.Mesh is not { } mesh)
                continue;
            var (x, z) = source.FromRoute(CornerOf(key));
            var offset = new float3((float)(x - cx), (float)-cy, (float)(z - cz));
            if (!view.Sees(offset + new float3((float)Cell * 0.5f, held.Pieces.Length == 0 ? 0f : (float)held.Pieces[0].A.Y, (float)Cell * 0.5f), (float)Cell * 0.75f + 20f))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var held in _cells.Values)
            held.Mesh?.Dispose();
        _cells.Clear();
        _round.Clear();
    }
}
