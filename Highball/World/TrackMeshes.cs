using System.Runtime.InteropServices;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

[StructLayout(LayoutKind.Sequential)]
public struct LineVertex(float3 position, float3 normal, float4 data)
{
    public float3 Position = position;
    public float3 Normal = normal;
    /// Across the line (m), along it (m, wrapping every 1200), the material and its style (material + 8 x style), and
    /// a material's own value: the rail centres' offset for ballast, height up the profile for rail, distance to the
    /// nearest junction for asphalt, a random tint for ties.
    public float4 Data = data;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 4, 24)];
}

/// One placed part (a tie, a tie plate): where it stands relative to its chunk and a random tint, the way it faces,
/// and how much longer across it is than as made (0: as made; a turnout's long timbers).
[StructLayout(LayoutKind.Sequential)]
public struct TieInstance(float4 positionRandom, float4 forward)
{
    public float4 PositionRandom = positionRandom;
    public float4 Forward = forward;

    public static readonly VertexAttribute[] Layout = [new(3, 4, 0), new(4, 4, 16)];
}

/// The materials line.frag knows.
public enum LineMaterial { Ballast, Rail, Asphalt, Gravel, Concrete, Painted, Steel, Mat }

/// One grade crossing placed on the route, as v2 carried it (its PlacedObject, Kind 2): where (degrees), the way its road runs
/// (degrees from +X towards +Z), the road's width, its surface (CrossingStyle) and that surface's texture (and a planked one's
/// asphalt, its fill).
public sealed record CrossingObject(long Id, double Lat, double Lon, double Heading, float Width, int Style, string? Surface, string? Fill);

/// A grade crossing's surface.
public enum CrossingStyle { Concrete = 0, Timber = 2, Asphalt = 3, Planked = 4 }

/// The ground the track's meshes stand on: the drawn ground's heights at the tiles' samples (gx east, gz south, Spacing metres
/// apart, Quads to a tile) and between them.
public interface IGroundHeights
{
    float Spacing { get; }
    int Quads { get; }
    bool TryHeight(int gx, int gz, out float height);
    float HeightAt(double x, double z);
}

/// One chunk's meshes as built, ready to upload: its vertices relative to the chunk's corner, its indices with the fades into the
/// ground last (Fades of them), and for a near chunk its ties and plates sorted by cell (TieCells, PlateCells: where each starts).
public sealed record ChunkMesh(LineVertex[] Vertices, uint[] Indices, int Fades, TieInstance[] Ties, TieInstance[] Plates, int[] TieCells, int[] PlateCells);

/// The roads and rails in 3D, built from the finished lines (NetworkLines) in square chunks: each chunk has a far mesh (ballast beds,
/// roads, bridges, switches' beds, crossings' decks) and a near one (rails, switches' and diamonds' ironwork, and the tie and tie
/// plate models placed as instances). Any chunk can be built on any thread.
///
/// Every shape is a cross-section swept along the line's centreline at its formation height: the ballast a trapezoid with 1:1.5
/// shoulders, the rail a 136 lb profile, roads a crowned-flat deck with gravel shoulders, bridges a deck on girders with railings,
/// on piers and abutments down to the ground (TrackMeshes.BridgeGroups.cs). From v2's NetworkMeshes, without its streaming,
/// edits, signals and other placed objects; switches are built set for their normal route.
public sealed partial class TrackMeshes
{
    public const float ChunkSize = 500f;

    private const float TieSpacing = 0.495f;   // 19.5 in
    private const float TieLength = 2.5908f;   // 8 ft 6 in
    private const float TieRise = 0.02f;       // tie top above the crib ballast
    private const float PlateDepth = 0.014f;   // the plate's rail seat above the tie
    private const float RoadRise = 0.06f;
    /// How far under a road's surface its shoulders start, at its very edge.
    private const float ShoulderUnder = 0.004f;
    private const float RailHeadHalf = 0.0373f;
    internal const float RailTop = 0.1857f;
    private const float Wrap = 1200f;
    /// Parts are sorted into Cells x Cells squares of each chunk, so each square can be drawn in the detail its distance calls for.
    public const int Cells = 10;
    public const float CellSize = ChunkSize / Cells;

    /// 136 lb rail, clockwise from the outside of the foot (x across, y up).
    internal static readonly (float U, float Y)[] RailProfile =
    [
        (-0.0762f, 0f), (-0.0762f, 0.011f), (-0.012f, 0.030f), (-0.0088f, 0.045f), (-0.0088f, 0.125f), (-0.025f, 0.140f),
        (-0.0373f, 0.145f), (-0.0373f, 0.178f), (-0.030f, RailTop), (0.030f, RailTop), (0.0373f, 0.178f), (0.0373f, 0.145f),
        (0.025f, 0.140f), (0.0088f, 0.125f), (0.0088f, 0.045f), (0.012f, 0.030f), (0.0762f, 0.011f), (0.0762f, 0f),
    ];

    public readonly record struct ChunkKey(int X, int Z);

    private readonly record struct Run(int Line, int First, int Last);

    private readonly NetworkLines _lines;
    private readonly IGroundHeights _source;
    private readonly Dictionary<ChunkKey, List<Run>> _runs = [];
    private readonly Dictionary<ChunkKey, List<Turnout>> _turnoutsByChunk = [];
    private readonly Dictionary<ChunkKey, List<CrossingAssembly>> _assembliesByChunk = [];
    private readonly Dictionary<ChunkKey, List<PlacedAt>> _crossingsByChunk = [];

    /// The switch kit's parts, right and left hand (Tools/Blender/turnouts.py); none if the files aren't there.
    private readonly Dictionary<int, Dictionary<string, Model.Part>> _kits;

    /// The switch kits and the bridge kit, read once for every build (a rebuild round an edit makes its own TrackMeshes).
    private static readonly Lazy<(Dictionary<int, Dictionary<string, Model.Part>>, Dictionary<string, Model.Part>?)> Kits = new(() =>
    {
        var kits = new Dictionary<int, Dictionary<string, Model.Part>>();
        Dictionary<string, Model.Part>? bridge = null;
        try
        {
            kits[1] = Model.LoadParts("Track/switch_kit_r.glb");
            kits[-1] = Model.LoadParts("Track/switch_kit_l.glb");
            if (File.Exists(RailWerkz.Core.IO.ContentPath.Model("Track/bridge_kit.glb")))
                bridge = Model.LoadParts("Track/bridge_kit.glb");
        }
        catch (Exception e)
        {
            RailWerkz.Core.Logging.Log.Warn($"Track kits: {e.Message}; switches and bridges are built without their castings and parts");
        }

        return (kits, bridge);
    });

    /// A grade crossing where it is (world metres), and its deck.
    private sealed record PlacedAt(CrossingObject Object, double X, double Z, CrossingDeck Deck);

    /// The stretches of each road (by line) that crossings' decks take the place of, along it.
    private readonly Dictionary<int, List<(float From, float To)>> _crossingGaps = [];

    /// The stretches of each track (by line) under crossings' panels, along it, where it lays no ties.
    private readonly Dictionary<int, List<(float From, float To)>> _crossingCovers = [];

    /// Through a crossover (two switches on side-by-side tracks joined by one track between them), long timbers span both
    /// tracks the whole way from one switch to the other, as they're laid: on one track (Spans, by line: its distances, the
    /// other track, and which side of it that is) its ties reach on under the other, and the other track's own ties and the
    /// crossover's are left out there (Skips, by line).
    private readonly Dictionary<int, List<(float From, float To, Leg Other, int Across, Leg Crossover)>> _crossoverSpans = [];

    /// The least clear ballast between two switches' timber ends in a crossover; closer than that, long timbers span both tracks.
    private const float CrossoverTieGap = 0.45f;
    private readonly Dictionary<int, List<(float From, float To)>> _crossoverSkips = [];

    /// The paints line.frag knows, by the name a model's parts use (TrackMaterials.Paints' first seven).
    private static readonly string[] Paints = ["Black", "White", "Galv", "Yellow", "Red", "Green", "Concrete"];

    /// lines: the finished track; ground: what it stands on (shaped to carry it); crossings: the route's grade crossings.
    public TrackMeshes(NetworkLines lines, IGroundHeights ground, IEnumerable<CrossingObject> crossings, RouteProjection projection)
    {
        _lines = lines;
        _source = ground;
        (_kits, _bridgeKit) = Kits.Value;
        FindRuns();
        PlaceCrossings(crossings, projection);
    }

    /// Every chunk anything's built in.
    public IEnumerable<ChunkKey> Chunks => _runs.Keys.Concat(_turnoutsByChunk.Keys).Concat(_assembliesByChunk.Keys).Concat(_crossingsByChunk.Keys)
        .Concat(_bridgesByChunk.Keys).Distinct();

    private Dictionary<string, Model.Part>? KitFor(Turnout t) => _kits.GetValueOrDefault(t.Side > 0 ? 1 : -1);

    /// Each turnout goes to the chunk its point of switch is in, and each crossing assembly to its own.
    private void FindTurnoutChunks()
    {
        foreach (var assembly in _lines.CrossingAssemblies)
        {
            var key = KeyAt(assembly.X, assembly.Z);
            if (!_assembliesByChunk.TryGetValue(key, out var list))
                _assembliesByChunk[key] = list = [];
            list.Add(assembly);
        }

        foreach (var turnout in _lines.Turnouts)
        {
            var key = KeyAt(turnout.X, turnout.Z);
            if (!_turnoutsByChunk.TryGetValue(key, out var list))
                _turnoutsByChunk[key] = list = [];
            list.Add(turnout);
        }

        FindCrossovers();
    }

    /// Every segment goes to the chunk its midpoint is in; consecutive ones in the same chunk, and of the same look (NetworkLines.LooksOf),
    /// make a run.
    private void FindRuns()
    {
        FindTurnoutChunks();
        foreach (var line in _lines.Lines)
        {
            Run? run = null;
            ChunkKey runKey = default;
            var looks = _lines.LooksOf(line);
            for (var i = 0; i < line.Count - 1; i++)
            {
                var key = KeyAt((line.X[i] + line.X[i + 1]) * 0.5, (line.Z[i] + line.Z[i + 1]) * 0.5);
                if (run is { } r && key == runKey && (looks is null || looks[i] == looks[i - 1]))
                {
                    run = r with { Last = i };
                    continue;
                }

                if (run is { } done)
                    AddRun(runKey, done);
                run = new Run(line.Index, i, i);
                runKey = key;
            }

            if (run is { } last)
                AddRun(runKey, last);
        }

        FindBridges();
    }

    /// Places the grade crossings and builds their decks: each road's stretch a deck takes the place of, and each track's under its
    /// panels, are left to the deck.
    private void PlaceCrossings(IEnumerable<CrossingObject> crossings, RouteProjection projection)
    {
        foreach (var o in crossings)
        {
            var p = projection.Forward(new GeoPoint(o.Lat, o.Lon));
            var (x, z) = (p.East, -p.North);
            var key = KeyAt(x, z);
            if (!_crossingsByChunk.TryGetValue(key, out var list))
                _crossingsByChunk[key] = list = [];
            var deck = Deck(o, x, z);
            list.Add(new PlacedAt(o, x, z, deck));
            if (deck.Gap is { } gap)
            {
                if (!_crossingGaps.TryGetValue(gap.Line, out var ofLine))
                    _crossingGaps[gap.Line] = ofLine = [];
                ofLine.Add((gap.From, gap.To));
                ofLine.Sort();
            }

            foreach (var (line, from, to) in deck.Covered ?? [])
            {
                if (!_crossingCovers.TryGetValue(line, out var ofLine))
                    _crossingCovers[line] = ofLine = [];
                ofLine.Add((from, to));
            }
        }
    }

    private void AddRun(ChunkKey key, Run run)
    {
        if (!_runs.TryGetValue(key, out var list))
            _runs[key] = list = [];
        list.Add(run);
    }

    public static ChunkKey KeyAt(double x, double z) => new((int)Math.Floor(x / ChunkSize), (int)Math.Floor(z / ChunkSize));

    /// A chunk's corner in world metres (x east, z south).
    public static float3 OriginOf(ChunkKey k) => new(k.X * ChunkSize, 0f, k.Z * ChunkSize);

    // --- Building. ---

    // --- Building (worker threads). ---

    private sealed class Builder
    {
        public readonly List<LineVertex> Vertices = [];
        public readonly List<uint> Indices = [];
        public float3 Origin;

        /// position relative to Origin.
        public uint Add(float3 position, float3 normal, float4 data)
        {
            Vertices.Add(new LineVertex(position, normal, data));
            return (uint)(Vertices.Count - 1);
        }

        public void Quad(uint a, uint b, uint c, uint d)
        {
            Indices.AddRange([a, b, c, b, d, c]);
        }

        /// The indices with the triangles of any fade into the ground (Gravel, Data.w below zero) last, and how many those are.
        public (uint[] Indices, int Fades) Sorted()
        {
            bool Fade(uint index)
            {
                var data = Vertices[(int)index].Data;
                return data.W < 0f && ((int)(data.Z + 0.5f) & 7) == (int)LineMaterial.Gravel;
            }

            var solid = new List<uint>(Indices.Count);
            var fades = new List<uint>();
            var broken = 0;
            for (var i = 0; i + 2 < Indices.Count; i += 3)
            {
                // A triangle with a corner off at infinity (or NaN) is left out: kept, it would take the chunk's bounds with it, and
                // the whole chunk (every bed and road in it) would be culled as never in view.
                if (!Finite(Indices[i]) || !Finite(Indices[i + 1]) || !Finite(Indices[i + 2]))
                {
                    broken++;
                    continue;
                }

                var into = Fade(Indices[i]) && Fade(Indices[i + 1]) && Fade(Indices[i + 2]) ? fades : solid;
                into.Add(Indices[i]);
                into.Add(Indices[i + 1]);
                into.Add(Indices[i + 2]);
            }

            if (broken > 0 && Interlocked.Increment(ref _brokenWarnings) <= 10)
                RailWerkz.Core.Logging.Log.Warn($"Line meshes: {broken} triangles with a corner not finite left out, in the chunk at {Origin.X:0}, {Origin.Z:0}");
            return ([.. solid, .. fades], fades.Count);
        }

        private bool Finite(uint index)
        {
            var p = Vertices[(int)index].Position;
            return float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        }
    }

    private static int _brokenWarnings;

    /// A centreline frame at a point: the point (relative to origin) and the horizontal right.
    private static (float3 Center, float3 Right) Frame(NetworkLine line, int p, float3 origin)
    {
        var a = Math.Max(p - 1, 0);
        var b = Math.Min(p + 1, line.Count - 1);
        var fx = (float)(line.X[b] - line.X[a]);
        var fz = (float)(line.Z[b] - line.Z[a]);
        var length = MathF.Max(MathF.Sqrt(fx * fx + fz * fz), 1e-5f);
        fx /= length;
        fz /= length;
        var center = new float3((float)(line.X[p] - origin.X), line.Y[p], (float)(line.Z[p] - origin.Z));
        return (center, new float3(-fz, 0f, fx));
    }

    /// How far either side of a road's point the way it runs there is taken over: a few centimetres' wander between neighbouring
    /// points, turned into the direction across, would swing a wide road's edges and lines from side to side.
    private const float RoadFrameReach = 6f;

    /// A road's frame at a point, its direction across taken from RoadFrameReach either side.
    private static (float3 Center, float3 Right) WideFrame(NetworkLine line, int p, float3 origin)
    {
        var (a, b) = (p, p);
        while (a > 0 && line.S[p] - line.S[a] < RoadFrameReach)
            a--;
        while (b < line.Count - 1 && line.S[b] - line.S[p] < RoadFrameReach)
            b++;
        if (a == b)
            return Frame(line, p, origin);
        var fx = (float)(line.X[b] - line.X[a]);
        var fz = (float)(line.Z[b] - line.Z[a]);
        var length = MathF.Max(MathF.Sqrt(fx * fx + fz * fz), 1e-5f);
        var center = new float3((float)(line.X[p] - origin.X), line.Y[p], (float)(line.Z[p] - origin.Z));
        return (center, new float3(-fz / length, 0f, fx / length));
    }

    private static float Code(LineMaterial material, int style = 0) => (int)material + 8 * style;

    /// A rail's code: its look's materials for its sides and its top, if it has its own (each a surface code, SurfaceTextures.UseTrack: the
    /// side's in bits 0 to 5, the top's above).
    private static float RailCode(TrackLook look) =>
        Code(LineMaterial.Rail, SurfaceTextures.UseTrack(look.RailSide) + (SurfaceTextures.UseTrack(look.RailTop) << 6));

    /// The oil absorbent mat's texture.
    private const string MatTexture = "Track/OilMat";

    /// How far either side of its track the oil absorbent mat reaches, and how far over the ties it lies.
    private const float MatHalf = 1.226f;
    private const float MatRise = 0.004f;

    /// An oil absorbent mat over the ties of one track of a line, from first to last: its Data.w how far across it from its track's middle.
    private static void Mat(Builder builder, NetworkLine line, int first, int last, float offset)
    {
        var code = Code(LineMaterial.Mat, TrackSurfaceBits(SurfaceTextures.UseTrack(MatTexture)));
        Sweep(builder, line, first, last, [(-MatHalf, 0f), (MatHalf, 0f)], _ => code, (_, u, _) => u, offset,
            NetworkLine.BallastHeight + TieRise + MatRise);
    }

    /// An asphalt code's surface texture (line.frag): 0 the roads' asphalt, 1 their dirt, otherwise 2 + its number (SurfaceTextures.All). Above the
    /// markings' lanes, way, marks and half width (bits 0 to 13); kept under 2^20 so the code's exact as a float.
    private static int SurfaceBits(int surface) => surface << 14;

    /// A ballast's or mat's material (SurfaceTextures.UseTrack's code), above the ballast's own style bits (0 to 4). Low, so
    /// the whole code stays small: it rides in a float the GPU interpolates across each triangle, and up past 2^22 it came out a whole
    /// number out in places, turning pixels of one material into another (as SurfaceTextures.RoadDirtCode says of dirt).
    private static int TrackSurfaceBits(int surface) => surface << 6;

    /// Sweeps a cross-section (u across, y up from the formation; listed so the solid is on the right) along points
    /// first..last, flat-shaded across and smooth along. material(edge) picks each edge's material; value(edge, u, y)
    /// its Data.w.
    private static void Sweep(Builder builder, NetworkLine line, int first, int last, (float U, float Y)[] section, Func<int, float> code,
        Func<int, float, float, float> value, float offset = 0f, float rise = 0f, bool smooth = false, bool capped = false) =>
        Sweep(builder, line, Enumerable.Range(first, last - first + 1).ToList(), section, code, value, offset, rise, smooth, capped);

    /// As above, with rings at only these points.
    private static void Sweep(Builder builder, NetworkLine line, List<int> points, (float U, float Y)[] section, Func<int, float> code,
        Func<int, float, float, float> value, float offset = 0f, float rise = 0f, bool smooth = false, bool capped = false)
    {
        var edges = section.Length - 1;
        // A closed section (its last corner its first) closed off at each end too, where asked.
        if (capped && points.Count >= 2 && section.Length >= 4 && section[0] == section[^1])
        {
            foreach (var (p, outward) in (ReadOnlySpan<(int, float)>)[(points[0], -1f), (points[^1], 1f)])
            {
                var (center, right) = Frame(line, p, builder.Origin);
                var forward = new float3(right.Z, 0f, -right.X) * outward;
                var corners = section[..^1];
                var first = (uint)builder.Vertices.Count;
                foreach (var (u, y) in corners)
                    builder.Add(center + right * (offset + u) + new float3(0f, rise + y, 0f), forward, new float4(offset + u, line.S[p] % Wrap, code(0), value(0, u, y)));
                // (Both ways round: a cap is seen from outside whichever way the section was drawn.)
                foreach (var (a, b, c) in Ears(corners))
                    builder.Indices.AddRange([first + (uint)a, first + (uint)b, first + (uint)c, first + (uint)a, first + (uint)c, first + (uint)b]);
            }
        }

        var start = (uint)builder.Vertices.Count;
        foreach (var p in points)
        {
            var (center, right) = Frame(line, p, builder.Origin);
            var v = line.S[p] % Wrap;
            for (var e = 0; e < edges; e++)
            {
                var (u0, y0) = section[e];
                var (u1, y1) = section[e + 1];
                var du = u1 - u0;
                var dy = y1 - y0;
                var len = MathF.Max(MathF.Sqrt(du * du + dy * dy), 1e-6f);
                var normal = right * (-dy / len) + new float3(0f, du / len, 0f);
                var (n0, n1) = smooth ? JoinNormals(section, e, right) : (normal, normal);
                builder.Add(center + right * (offset + u0) + new float3(0f, rise + y0, 0f), n0, new float4(offset + u0, v, code(e), value(e, u0, y0)));
                builder.Add(center + right * (offset + u1) + new float3(0f, rise + y1, 0f), n1, new float4(offset + u1, v, code(e), value(e, u1, y1)));
            }
        }

        var ring = (uint)(edges * 2);
        for (var p = 0; p < points.Count - 1; p++)
        {
            for (var e = 0; e < edges; e++)
            {
                var a = start + (uint)p * ring + (uint)e * 2;
                builder.Quad(a, a + 1, a + ring, a + ring + 1);
            }
        }
    }

    /// A simple outline cut into triangles, by its corners' indices (ear clipping).
    private static List<(int A, int B, int C)> Ears((float U, float Y)[] outline)
    {
        var left = Enumerable.Range(0, outline.Length).ToList();
        var area = 0f;
        for (var i = 0; i < outline.Length; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
            area += a.U * b.Y - b.U * a.Y;
        }

        var turn = MathF.Sign(area);
        static float Cross((float U, float Y) a, (float U, float Y) b, (float U, float Y) c) => (b.U - a.U) * (c.Y - a.Y) - (b.Y - a.Y) * (c.U - a.U);
        var triangles = new List<(int, int, int)>();
        var guard = outline.Length * outline.Length;
        while (left.Count > 3 && guard-- > 0)
        {
            for (var k = 0; k < left.Count; k++)
            {
                var (ia, ib, ic) = (left[(k + left.Count - 1) % left.Count], left[k], left[(k + 1) % left.Count]);
                var (a, b, c) = (outline[ia], outline[ib], outline[ic]);
                if (Cross(a, b, c) * turn <= 1e-6f)
                    continue;
                var inside = false;
                foreach (var j in left)
                {
                    if (j == ia || j == ib || j == ic)
                        continue;
                    var q = outline[j];
                    if (Cross(a, b, q) * turn > 0f && Cross(b, c, q) * turn > 0f && Cross(c, a, q) * turn > 0f)
                    {
                        inside = true;
                        break;
                    }
                }

                if (inside)
                    continue;
                triangles.Add((ia, ib, ic));
                left.RemoveAt(k);
                break;
            }
        }

        if (left.Count == 3)
            triangles.Add((left[0], left[1], left[2]));
        return triangles;
    }

    /// The normals at the ends of a cross-section's edge, each halfway to its neighbour's, so a curved section shades as a curve.
    private static (float3 Start, float3 End) JoinNormals((float U, float Y)[] section, int e, float3 right)
    {
        float3 Of(int i)
        {
            var (du, dy) = (section[i + 1].U - section[i].U, section[i + 1].Y - section[i].Y);
            var len = MathF.Max(MathF.Sqrt(du * du + dy * dy), 1e-6f);
            return right * (-dy / len) + new float3(0f, du / len, 0f);
        }

        var own = Of(e);
        var start = e > 0 ? MathEx.Normalize(own + Of(e - 1)) : own;
        var end = e + 2 < section.Length ? MathEx.Normalize(own + Of(e + 1)) : own;
        return (start, end);
    }

    /// How far out from its toe the ballast fades into the ground, and how far above the ground it ends up, clear of its unevenness.
    private const float Fading = NetworkLine.BedFade;
    private const float GivesOut = 0.04f;

    /// Runs split where the structure changes, each with points first..last (inclusive).
    private static IEnumerable<(int First, int Last, Structure Structure)> Spans(NetworkLine line, Run run)
    {
        var start = run.First;
        for (var s = run.First; s <= run.Last; s++)
        {
            if (s == run.Last || line.Structures[s + 1] != line.Structures[s])
            {
                yield return (start, s + 1, line.Structures[s]);
                start = s + 1;
            }
        }
    }

    /// A chunk's far mesh: the beds, roads and bridges, the switches' beds and the crossings' decks.
    public ChunkMesh BuildFar(ChunkKey key)
    {
        var builder = new Builder { Origin = OriginOf(key) };
        if (_crossingsByChunk.TryGetValue(key, out var placed))
            foreach (var crossing in placed)
                CrossingSurface(builder, crossing);
        foreach (var run in _runs.GetValueOrDefault(key) ?? [])
        {
            var line = _lines.Lines[run.Line];
            foreach (var (first, last, structure) in Spans(line, run))
            {
                if (structure == Structure.Tunnel)
                    continue;

                // A mapped track's bridge, once track's been laid across it, isn't needed either.
                if (line.Mark && structure == Structure.Bridge && Enumerable.Range(first, last - first + 1).All(p => _lines.UnderTrack(line.X[p], line.Z[p], MarkCovered)))
                    continue;

                // (A mapped track's mark isn't a mesh: the ground has it, NetworkLines.DrapeMarks. Its bridge is its whole structure's, below.)
                if (line.Rail)
                    FarRail(builder, _lines, line, first, last, structure == Structure.Bridge);
                else if (!line.Mark)
                    Road(builder, _lines, line, first, last, structure == Structure.Bridge);
            }
        }

        if (_bridgesByChunk.TryGetValue(key, out var bridges))
            foreach (var bridge in bridges)
                BuildBridge(builder, bridge);

        if (_turnoutsByChunk.TryGetValue(key, out var turnouts))
            foreach (var turnout in turnouts)
                SwitchBed(builder, turnout, _lines.Turnouts);

        var (indices, fades) = builder.Sorted();
        return new ChunkMesh([.. builder.Vertices], indices, fades, [], [], [], []);
    }


    private static void FarRail(Builder builder, NetworkLines lines, NetworkLine line, int first, int last, bool bridge)
    {
        if (line.Embedded)
        {
            // Street track laid by hand has a pavement of its own; a mapped tramway's already in its road.
            if (line.Bed == TrackBed.Street)
                Sweep(builder, line, first, last, [(-1.9f, RoadRise + 0.012f), (1.9f, RoadRise + 0.012f)], _ => Code(LineMaterial.Asphalt, 2 + (int)MathF.Round(1.9f * 8f) * 64), (_, _, _) => 1000f);
            return;
        }

        // On sunken track the rock's only solid between the rails and starts to give way under the ties' ends.
        var sunken = line.Bed == TrackBed.Sunken && !bridge;
        var w = sunken ? line.BallastHalfTop - 0.7f : line.BallastHalfTop;
        var fading = sunken ? Fading * 1.4f : Fading;
        var h = NetworkLine.BallastHeight;
        var railOffset = line.Gauge * 0.5f + RailHeadHalf;
        // (A bed this low lies on the ground: it's told to cast no shadow, see shadow_line.vert.)
        // (Its look's ballast texture, if it has one of its own: SurfaceBits, as an asphalt code carries its surface.)
        var ballast = Code(LineMaterial.Ballast, line.Tracks + (line.Disused ? 8 : 0) + (!bridge && line.BedHeight < 0.12f ? 16 : 0) +
                                                 TrackSurfaceBits(SurfaceTextures.UseTrack(lines.LookAt(line, first).Ballast)));

        if (!bridge)
        {
            // The ballast, heaped as loose rock lies: rounded over from the top, down its slope, and easing out onto the ground, where
            // the last of it fades in among the ground's own. The lower the bed, the shorter its slope.
            // (A straight cut, BedSection: its slopes go on straight to just under the ground.)
            const int curve = BedCurve;
            const int edges = curve * 2 + 5;
            // (The fade in the ballast's own material, if it has one: drawn under the bed's edge, a different one showed through it.)
            var gravel = Code(LineMaterial.Gravel, TrackSurfaceBits(SurfaceTextures.UseTrack(lines.LookAt(line, first).Ballast)));
            float Edge(int e) => e == 0 || e == edges - 1 ? gravel : ballast;

            (float U, float Y)[] Section(float left, float right, float drop, float sink) => NetworkLines.BedSection(line, bridge, left, right, drop, sink);

            // Through a turnout the normal route's bed widens out to the reverse route's far side. The reverse route lays its own
            // bed all the same, just under it where they overlap, so whatever the turnouts around do there's always ballast
            // under the track.
            // (A switch with a surface of its own takes its routes' beds over instead: see SwitchBed.)
            var zones = line.TurnoutZones.Where(z => z.Ballast.To > z.Ballast.From && !SwitchBedOf(z.Turnout).Ok).ToList();
            var cuts = SwitchBedCuts(line);
            var widen = zones.Where(z => z.Normal).ToList();
            var under = zones.Where(z => !z.Normal).Select(z => z.Ballast).ToList();
            // (And under another track's bed where it crosses it at a diamond, both level there: further, for the ballast's grain.)
            var crossed = line.BedDrops;
            const float crossedDepth = 0.012f;
            var depth = 0.003f * (1 + line.Index % 5);
            var at = new List<float> { line.S[first], line.S[last] };
            for (var p = first + 1; p < last; p++)
                at.Add(line.S[p]);
            foreach (var zone in widen)
            {
                for (var s = zone.Ballast.From; s <= zone.Ballast.To; s += Turnout.SpreadStep)
                    at.Add(s);
                at.Add(zone.Ballast.From - 0.001f);
                at.Add(zone.Ballast.To);
                at.Add(zone.Ballast.To + 0.001f);
            }

            foreach (var (from, to) in under.Concat(crossed))
                at.AddRange((float[])[from - 0.5f, from, to, to + 0.5f]);

            foreach (var (from, to) in cuts)
                at.AddRange((float[])[from, to]);

            // The bed in pieces, broken where a switch's surface takes over.
            bool Cut(float a, float b) => cuts.Any(c => a < c.To - 1e-3f && b > c.From + 1e-3f);
            var kept = at.Where(s => s >= line.S[first] && s <= line.S[last] && !cuts.Any(c => s > c.From + 1e-3f && s < c.To - 1e-3f)).Order().Distinct().ToList();
            var pieces = new List<List<float>>();
            for (var i = 0; i < kept.Count; i++)
            {
                if (i == 0 || Cut(kept[i - 1], kept[i]))
                    pieces.Add([]);
                pieces[^1].Add(kept[i]);
            }

            foreach (var piece in pieces)
            {
            var start = (uint)builder.Vertices.Count;
            var rings = 0;
            foreach (var s in piece)
            {
                var (left, right) = (0f, 0f);
                foreach (var zone in widen)
                {
                    if (s < zone.Ballast.From || s > zone.Ballast.To)
                        continue;
                    var t = zone.Turnout;
                    var extra = t.SpreadAt(MathF.Abs(s - t.Normal.Start));
                    if (t.Side * t.Normal.Direction > 0)
                        right = MathF.Max(right, extra);
                    else
                        left = MathF.Max(left, extra);
                }

                var drop = 0f;
                foreach (var (from, to) in under)
                    drop = MathF.Max(drop, depth * Math.Clamp(MathF.Min(s - from + 0.5f, to + 0.5f - s) / 0.5f, 0f, 1f));
                foreach (var (from, to) in crossed)
                    drop = MathF.Max(drop, crossedDepth * Math.Clamp(MathF.Min(s - from + 0.5f, to + 0.5f - s) / 0.5f, 0f, 1f));

                var (center, across) = FrameAt(line, s, builder.Origin);
                var profile = Section(left, right, drop, line.SinkAt(s));
                // (Not the fade past the toes: the ground lays the ballast's stones into itself there, terrain.frag.)
                for (var e = 1; e < edges - 1; e++)
                {
                    var (n0, n1) = JoinNormals(profile, e, across);
                    var (u0, y0) = profile[e];
                    var (u1, y1) = profile[e + 1];
                    // The fade runs on in under the taper, as far as the toe: it's drawn first, so the solid rock lies over it.
                    if (e == 0)
                        (u1, y1) = profile[2];
                    else if (e == edges - 1)
                        (u0, y0) = profile[e - 1];
                    // Data.w: the rail centres' offset for the shader's rock, or in the fade how far in from where it gives out.
                    var (w0, w1) = e == 0 ? (-0.3f, -Fading - 0.3f) : e == edges - 1 ? (-Fading - 0.3f, -0.3f) : (railOffset, railOffset);
                    builder.Add(center + across * u0 + new float3(0f, y0, 0f), n0, new float4(u0, s % Wrap, Edge(e), w0));
                    builder.Add(center + across * u1 + new float3(0f, y1, 0f), n1, new float4(u1, s % Wrap, Edge(e), w1));
                }

                rings++;
            }

            var ring = (uint)((edges - 2) * 2);
            for (var r = 0; r < rings - 1; r++)
            {
                for (var e = 0; e < edges - 2; e++)
                {
                    var q = start + (uint)r * ring + (uint)e * 2;
                    builder.Quad(q, q + 1, q + ring, q + ring + 1);
                }
            }
            }

            // Where the track stops, the bed's own section's turned round its end, so the cap's the same shape, shade and fade as the bed.
            // (At a bridge it stops against the abutment's retaining walls instead: see Piers.)
            void BedEnd(float at, float way)
            {
                const int steps = 8;
                var (centre, side) = FrameAt(line, at, builder.Origin);
                var ahead = new float3(side.Z, 0f, -side.X) * way;
                var profile = Section(0f, 0f, 0f, line.SinkAt(at));
                var outside = profile.Skip(curve + 3).ToArray();
                var section = new (float U, float Y)[outside.Length + 1];
                section[0] = (0f, outside[0].Y);
                outside.CopyTo(section, 1);
                // (Not the fade past the toe: the ground has that, terrain.frag.)
                var count = section.Length - 2;
                // (No tracks to paint on it from afar, unlike the bed.)
                var rock = Code(LineMaterial.Ballast, (line.Disused ? 8 : 0) + (line.BedHeight < 0.12f ? 16 : 0) + TrackSurfaceBits(SurfaceTextures.UseTrack(lines.LookAt(line, first).Ballast)));
                foreach (var hand in (float[])[-1f, 1f])
                {
                    var first2 = (uint)builder.Vertices.Count;
                    for (var i = 0; i <= steps; i++)
                    {
                        var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * i / steps);
                        var radial = side * (hand * cos) + ahead * sin;
                        for (var e = 0; e < count; e++)
                        {
                            var (n0, n1) = JoinNormals(section, e, radial);
                            foreach (var (point, normal) in (ReadOnlySpan<((float U, float Y), float3)>)[(section[e], n0), (section[e + 1], n1)])
                                builder.Add(centre + radial * point.U + new float3(0f, point.Y, 0f), normal,
                                    new float4(hand * point.U * cos, (at + way * point.U * sin) % Wrap, rock, railOffset));
                        }
                    }

                    var round = (uint)(count * 2);
                    for (var r = 0u; r < steps; r++)
                        for (var e = 0u; e < count; e++)
                        {
                            var q = first2 + r * round + e * 2;
                            builder.Quad(q, q + 1, q + round, q + round + 1);
                        }
                }
            }

            if (first == 0 && !lines.TrackContinues(line, line.X[first], line.Z[first]))
                BedEnd(line.S[first], -1f);
            if (last == line.Count - 1 && !lines.TrackContinues(line, line.X[last], line.Z[last]))
                BedEnd(line.S[last], 1f);

            // Where the bed runs onto a bridge, its section's closed off straight down into the ground: past the abutment's own width
            // nothing else stands across its end, and the hollow under its slopes was left open.
            void BedFace(float at, float way)
            {
                const float below = 4f;
                var (centre, side) = FrameAt(line, at, builder.Origin);
                var ahead = new float3(side.Z, 0f, -side.X) * way;
                var profile = Section(0f, 0f, 0f, line.SinkAt(at));
                var rock = Code(LineMaterial.Ballast, (line.Disused ? 8 : 0) + (line.BedHeight < 0.12f ? 16 : 0) + TrackSurfaceBits(SurfaceTextures.UseTrack(lines.LookAt(line, first).Ballast)));
                // (Both ways round: it's seen from under the bridge and from beside the bank.)
                foreach (var facing in (float[])[1f, -1f])
                {
                    var normal = ahead * facing;
                    var begin = (uint)builder.Vertices.Count;
                    for (var e = 1; e < edges - 1; e++)
                    {
                        var (u, y) = profile[e];
                        builder.Add(centre + side * u + new float3(0f, y, 0f), normal, new float4(u, (at + y) % Wrap, rock, railOffset));
                        builder.Add(centre + side * u + new float3(0f, y - below, 0f), normal, new float4(u, (at + y - below) % Wrap, rock, railOffset));
                    }

                    for (var e = 0u; e + 1 < edges - 2; e++)
                    {
                        var q = begin + e * 2;
                        if (facing > 0f)
                            builder.Quad(q, q + 1, q + 2, q + 3);
                        else
                            builder.Quad(q + 2, q + 3, q, q + 1);
                    }
                }
            }

            // (Only where no finer ground's laid over its end: there the ground meets the abutment itself, and the face showed as a box
            // hanging under the deck's end.)
            if (first > 0 && line.Structures[first - 1] == Structure.Bridge && !lines.FineGroundAt(line.X[first], line.Z[first]))
                BedFace(line.S[first], -1f);
            if (last < line.Count - 1 && last < line.Structures.Length && line.Structures[last] == Structure.Bridge && !lines.FineGroundAt(line.X[last], line.Z[last]))
                BedFace(line.S[last], 1f);

            return;
        }

        // Its ballast on a concrete slab as wide as its share of the bridge's deck (the bridge's edges, railings and the deck between
        // tracks are its whole structure's, NetworkMeshes.BridgeGroups.cs), closed off at each end.
        var concrete = Code(LineMaterial.Concrete);
        var slab = BridgePlanner.DeckHalf(line);
        (float, float)[] section =
        [
            (-slab, -0.25f), (-slab, 0.05f), (-w - 0.55f, 0.05f), (-w, h), (w, h), (w + 0.55f, 0.05f), (slab, 0.05f), (slab, -0.25f), (-slab, -0.25f),
        ];
        Sweep(builder, line, first, last, section, e => e is 2 or 3 or 4 ? ballast : concrete, (_, _, _) => railOffset, capped: true);
    }

    /// How near a mark's middle built track has to run for the mark to go, in metres: less than tracks side by side are apart.
    private const double MarkCovered = 3.0;

    /// What a road's top is drawn in: its pavement with its markings, or gravel.
    private static float RoadSurface(NetworkLine line, int marks) => line.Unpaved
        ? line.Mark ? Code(LineMaterial.Gravel) : Code(LineMaterial.Asphalt, SurfaceBits(SurfaceTextures.RoadDirtCode))
        : Code(LineMaterial.Asphalt, line.Lanes + (line.Oneway ? 8 : 0) + marks * 16 + (int)MathF.Round(line.Width * 4f) * 64);

    /// A road, but for the stretches a crossing's deck takes the place of.
    private void Road(Builder builder, NetworkLines lines, NetworkLine line, int first, int last, bool bridge)
    {
        // A scrap of road come to nothing at a crossing's end (NetworkLines.SnapRoadsToPads).
        if (line.S[line.Count - 1] - line.S[0] < NetworkLines.MinRoadLength)
            return;
        var start = first;
        if (!bridge && _crossingGaps.TryGetValue(line.Index, out var gaps))
            foreach (var (from, to) in gaps)
            {
                // From the first point on the deck's ramp to the last, so the road's end lies just under the ramp's.
                var (inFrom, inTo) = (-1, -1);
                for (var p = start; p <= last; p++)
                    if (line.S[p] >= from && line.S[p] <= to)
                        (inFrom, inTo) = (inFrom < 0 ? p : inFrom, p);
                if (inFrom < 0)
                    continue;
                if (inFrom > start)
                    RoadStretch(builder, lines, line, start, inFrom, false);
                start = inTo;
            }

        if (start < last)
            RoadStretch(builder, lines, line, start, last, bridge);
    }

    private static void RoadStretch(Builder builder, NetworkLines lines, NetworkLine line, int first, int last, bool bridge)
    {
        var half = line.Width * 0.5f;
        var taper = RoadTaper(lines, line);
        var marks = line.Unpaved ? 0 : (RoadClass)line.Class switch
        {
            RoadClass.Highway => 3,
            RoadClass.Major => 2,
            RoadClass.Minor => 1,
            _ => 0,
        };
        var surface = RoadSurface(line, marks);
        float Junction(int p) => line.Junction.Length > p ? MathF.Min(line.Junction[p], 1000f) : 1000f;

        // Data.w is per point, so the sweep's value callback can't see it; patch it in after.
        var start = builder.Vertices.Count;
        var rings = RoadRings(line, first, last, Junction, taper);
        if (!bridge)
        {
            RoadSweep(builder, lines, line, rings, taper, h => [(-h, RoadRise), (h, RoadRise)], _ => surface);
        }
        else
        {
            var concrete = Code(LineMaterial.Concrete);
            // A slab with a low curb each side. Its steel's in BridgeSteel.
            var (_, _, curb) = DeckOf(line);
            RoadSweep(builder, lines, line, rings, taper, h =>
            [
                (-h - 0.55f, -0.25f), (-h - 0.55f, curb), (-h, curb), (-h, RoadRise), (h, RoadRise), (h, curb),
                (h + 0.55f, curb), (h + 0.55f, -0.25f), (-h - 0.55f, -0.25f),
            ], e => e == 3 ? surface : concrete);
        }

        var perRing = (builder.Vertices.Count - start) / rings.Count;

        // The shoulders, separate from the surface: from right at its edge, a hair under it (so they stay under any road that
        // crosses this one, and the surface's edge never hangs out over them), down and out.
        if (!bridge)
        {
            var gravel = Code(LineMaterial.Gravel);
            RoadSweep(builder, lines, line, rings, taper, h => [(-h - ShoulderOut, RoadRise - ShoulderDrop), (-h, RoadRise - ShoulderUnder)], _ => gravel);
            RoadSweep(builder, lines, line, rings, taper, h => [(h, RoadRise - ShoulderUnder), (h + ShoulderOut, RoadRise - ShoulderDrop)], _ => gravel);
        }

        for (var r = 0; r < rings.Count; r++)
        {
            var junction = Junction(rings[r]);
            for (var k = 0; k < perRing; k++)
            {
                var index = start + r * perRing + k;
                var v = builder.Vertices[index];
                v.Data.W = junction;
                builder.Vertices[index] = v;
            }
        }

        if (!bridge)
        {
            if (first == 0)
                EndPatch(builder, lines, line, 0, surface);
            if (last == line.Count - 1)
                EndPatch(builder, lines, line, last, surface);
        }
    }

    /// The half width of a road at each point. Where it carries on into a road of another width, both ease to the width halfway
    /// between them over the last stretch, so the edge runs on without a step.
    private static Func<int, float> RoadTaper(NetworkLines lines, NetworkLine line)
    {
        var half = line.Width * 0.5f;
        var length = line.S[line.Count - 1];
        var ends = new List<(float From, float Reach, float Change)>();
        foreach (var point in (int[])[0, line.Count - 1])
        {
            if (lines.Continuing(line, point) is not { } other || MathF.Abs(other.Line.Width - line.Width) < 0.01f)
                continue;
            var change = (other.Line.Width - line.Width) * 0.25f;
            // Long enough to read as a road widening, and it never reaches past the road's middle.
            var reach = MathF.Min(MathF.Max(60f, MathF.Abs(change) * 30f), length * 0.5f);
            ends.Add((line.S[point], reach, change));
        }

        if (ends.Count == 0)
            return _ => half;
        return p =>
        {
            var at = half;
            foreach (var (from, reach, change) in ends)
            {
                var t = Math.Clamp(1f - MathF.Abs(line.S[p] - from) / MathF.Max(reach, 1e-3f), 0f, 1f);
                at += change * t * t * (3f - 2f * t);
            }

            return at;
        };
    }

    /// A road's frame at a point: at an end that carries on into another road, square to the two of them, so they meet edge to edge.
    private static (float3 Center, float3 Right) RoadFrame(NetworkLines lines, NetworkLine line, int p, float3 origin)
    {
        var (center, right) = WideFrame(line, p, origin);
        if (p < line.Shift.Length)
            center += right * line.Shift[p];
        // An end on a grade crossing's pad end is squared to the crossing's deck, whose ramp ends there square across the pad: the
        // road's own heading, averaged back along it, can lie a degree or so off that and leave a wedge between the two.
        if ((p == 0 || p == line.Count - 1) && !line.Rail && !line.Mark)
            foreach (var pad in lines.Pads)
            {
                var (t, w) = pad.Local(line.X[p], line.Z[p]);
                if (MathF.Abs(w) > pad.Half + 1f || MathF.Min(MathF.Abs(t - pad.From), MathF.Abs(t - pad.To)) > 0.05f)
                    continue;
                var across = new float3((float)-pad.Dz, 0f, (float)pad.Dx);
                return (center, Dot(across, right) < 0f ? across * -1f : across);
            }

        if ((p != 0 && p != line.Count - 1) || lines.Continuing(line, p) is not { } other)
            return (center, right);

        var (_, theirs) = Frame(other.Line, other.Point, origin);
        // Running the same way along the join when one line's end meets the other's start; the opposite when ends meet ends.
        if ((p == 0) == (other.Point == 0))
            theirs = new float3(-theirs.X, 0f, -theirs.Z);
        var sum = right + theirs;
        return (center, sum / MathF.Max(MathF.Sqrt(sum.X * sum.X + sum.Z * sum.Z), 1e-5f));
    }

    /// Sweeps a road's cross-section, made for the half width at each ring. The markings' position across is kept in proportion to
    /// the nominal width, so lane lines narrow with the road rather than running off its edge.
    private static void RoadSweep(Builder builder, NetworkLines lines, NetworkLine line, List<int> points, Func<int, float> halfAt,
        Func<float, (float U, float Y)[]> section, Func<int, float> code)
    {
        var nominal = line.Width * 0.5f;
        // Where the edge lines are painted in from each edge (as line.frag lays them out): the markings are laid out for the
        // nominal width, so where the road's narrower or wider (easing into the next) they're moved and stretched to keep the edge
        // lines that far in from the real edges, and so carry on unbroken into the next road's.
        var marks = line.Unpaved ? 0 : (RoadClass)line.Class switch { RoadClass.Highway => 3, RoadClass.Major => 2, RoadClass.Minor => 1, _ => 0 };
        var (inner, outer) = marks == 3 ? (1.2f, 3.0f) : (0.5f, 0.5f);
        var leftIn = line.Oneway ? inner : outer;
        var start = (uint)builder.Vertices.Count;
        var edges = 0;
        foreach (var p in points)
        {
            var (center, right) = RoadFrame(lines, line, p, builder.Origin);
            var half = halfAt(p);
            var (scale, shift) = (nominal / MathF.Max(half, 0.1f), 0f);
            if (marks >= 2 && half - outer - (-half + leftIn) > 0.5f && nominal - outer - (-nominal + leftIn) > 0.5f)
            {
                scale = (nominal - outer - (-nominal + leftIn)) / (half - outer - (-half + leftIn));
                shift = nominal - outer - scale * (half - outer);
            }
            var ring = section(half);
            edges = ring.Length - 1;
            var v = line.S[p] % Wrap;
            for (var e = 0; e < edges; e++)
            {
                var (u0, y0) = ring[e];
                var (u1, y1) = ring[e + 1];
                var (du, dy) = (u1 - u0, y1 - y0);
                var len = MathF.Max(MathF.Sqrt(du * du + dy * dy), 1e-6f);
                var normal = right * (-dy / len) + new float3(0f, du / len, 0f);
                builder.Add(center + right * u0 + new float3(0f, y0, 0f), normal, new float4(u0 * scale + shift, v, code(e), 0f));
                builder.Add(center + right * u1 + new float3(0f, y1, 0f), normal, new float4(u1 * scale + shift, v, code(e), 0f));
            }
        }

        var rings = (uint)(edges * 2);
        for (var p = 0; p < points.Count - 1; p++)
        {
            for (var e = 0; e < edges; e++)
            {
                var a = start + (uint)p * rings + (uint)e * 2;
                builder.Quad(a, a + 1, a + rings, a + rings + 1);
            }
        }
    }

    /// The points of a road that need a ring: the rest lie on the straight between their neighbours, across the ground and
    /// in height, closely enough not to show, and their markings' distance from a junction and its width run evenly. No span
    /// crosses where the texture's distance wraps.
    private static List<int> RoadRings(NetworkLine line, int first, int last, Func<int, float> junction, Func<int, float> halfAt)
    {
        const double across = 0.03;
        const float height = 0.015f;
        const float marking = 0.25f;
        const int longest = 100;

        var kept = new List<int> { first };
        var from = first;
        for (var to = first + 2; to <= last; to++)
        {
            var (dx, dz) = (line.X[to] - line.X[from], line.Z[to] - line.Z[from]);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-6);
            // Where the width's changing, rings close together: the markings are stretched to it ring by ring, and over a long
            // quad its two triangles would bend them at the diagonal.
            var fits = to - from <= longest && (int)(line.S[to] / Wrap) == (int)(line.S[from] / Wrap) && MathF.Abs(halfAt(to) - halfAt(from)) <= 0.03f;
            for (var q = from + 1; q < to && fits; q++)
            {
                var t = (line.S[q] - line.S[from]) / MathF.Max(line.S[to] - line.S[from], 1e-5f);
                fits = Math.Abs((line.X[q] - line.X[from]) * dz - (line.Z[q] - line.Z[from]) * dx) / length <= across &&
                       MathF.Abs(line.Y[q] - (line.Y[from] + (line.Y[to] - line.Y[from]) * t)) <= height &&
                       MathF.Abs(junction(q) - (junction(from) + (junction(to) - junction(from)) * t)) <= marking &&
                       MathF.Abs(halfAt(q) - (halfAt(from) + (halfAt(to) - halfAt(from)) * t)) <= 0.04f;
            }

            if (fits)
                continue;
            from = to - 1;
            kept.Add(from);
        }

        if (kept[^1] != last)
            kept.Add(last);
        return kept;
    }

    /// The surface between road ends meeting at a node, where they'd otherwise leave a wedge: the outline around their end
    /// corners, as few triangles as it has corners less two, and nothing at all where they meet in line or a road just stops.
    /// Laid by the first of the ends, a hair below the roads so their own surfaces win; no markings (junction distance 0).
    private static void EndPatch(Builder builder, NetworkLines lines, NetworkLine line, int point, float code)
    {
        var ends = lines.EndsMeetingAt(line, point);
        if (ends.Count < 2 || ends[0].Line != line || ends[0].Point != point || lines.Continuing(line, point) is not null)
            return;

        var corners = new List<float3>(ends.Count * 2);
        var rise = RoadRise - 0.01f;
        foreach (var (other, p) in ends)
        {
            var (center, right) = Frame(other, p, builder.Origin);
            if (p < other.Shift.Length)
                center += right * other.Shift[p];
            var half = other.Width * 0.5f;
            var (near, far) = other.Mark
                ? (other.Drape[p * NetworkLine.MarkPoints], other.Drape[p * NetworkLine.MarkPoints + NetworkLine.MarkPoints - 1])
                : (center.Y, center.Y);
            corners.Add(new float3(center.X - right.X * half, near + rise, center.Z - right.Z * half));
            corners.Add(new float3(center.X + right.X * half, far + rise, center.Z + right.Z * half));
        }

        var hull = Outline(corners);
        var area = 0f;
        for (var i = 1; i + 1 < hull.Count; i++)
            area += MathF.Abs((hull[i].X - hull[0].X) * (hull[i + 1].Z - hull[0].Z) - (hull[i].Z - hull[0].Z) * (hull[i + 1].X - hull[0].X)) * 0.5f;
        if (hull.Count < 3 || area < 0.05f)
            return;

        var up = new float3(0f, 1f, 0f);
        var data = new float4(0f, line.S[point] % Wrap, code, 0f);
        var first = builder.Add(hull[0], up, data);
        var previous = builder.Add(hull[1], up, data);
        for (var i = 2; i < hull.Count; i++)
        {
            var next = builder.Add(hull[i], up, data);
            builder.Indices.AddRange([first, previous, next]);
            previous = next;
        }
    }

    /// The convex outline around points on the ground, from +X towards +Z.
    private static List<float3> Outline(List<float3> points)
    {
        var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Z).ToList();
        static float Turn(float3 a, float3 b, float3 c) => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        var hull = new List<float3>();
        foreach (var pass in (IEnumerable<float3>[])[sorted, Enumerable.Reverse(sorted)])
        {
            var floor = hull.Count + 1;
            foreach (var p in pass)
            {
                while (hull.Count > floor && Turn(hull[^2], hull[^1], p) <= 1e-4f)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    /// A box's four sides from bottom to top: center on the ground plane, half extents along right and forward.
    private static void Box(Builder builder, float3 center, float3 right, float3 forward, float bottom, float top, float4 data)
    {
        float3[] corners = [center - right - forward, center + right - forward, center + right + forward, center - right + forward];
        for (var i = 0; i < 4; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % 4];
            var edge = b - a;
            var normal = MathEx.Normalize(new float3(edge.Z, 0f, -edge.X));
            var v0 = builder.Add(new float3(a.X, bottom, a.Z), normal, data);
            var v1 = builder.Add(new float3(b.X, bottom, b.Z), normal, data);
            var v2 = builder.Add(new float3(a.X, top, a.Z), normal, data);
            var v3 = builder.Add(new float3(b.X, top, b.Z), normal, data);
            builder.Quad(v0, v1, v2, v3);
        }
    }

    /// A chunk's near mesh: the rails, the switches' blades (set for their normal route) and ironwork, the diamonds, and the ties and
    /// plates.
    public ChunkMesh BuildNear(ChunkKey key)
    {
        var builder = new Builder { Origin = OriginOf(key) };
        var ties = new List<TieInstance>();
        var plates = new List<TieInstance>();
        if (_turnoutsByChunk.TryGetValue(key, out var turnouts))
            foreach (var turnout in turnouts)
            {
                TurnoutRails(builder, turnout);
                Blades(builder, turnout, 0f);
                if (KitFor(turnout) is { } parts)
                {
                    KitFixed(builder, turnout, parts);
                    KitMoving(builder, turnout, parts, 0f);
                }
            }

        if (_assembliesByChunk.TryGetValue(key, out var assemblies))
            foreach (var assembly in assemblies)
                DiamondBuild(builder, assembly);
        foreach (var run in _runs.GetValueOrDefault(key) ?? [])
        {
            var line = _lines.Lines[run.Line];
            if (!line.Rail || line.Disused)
                continue;

            foreach (var (first, last, structure) in Spans(line, run))
            {
                if (structure == Structure.Tunnel)
                    continue;

                var railOffset = line.Gauge * 0.5f + RailHeadHalf;
                var baseY = line.Embedded ? RoadRise + 0.005f - RailTop : NetworkLine.BallastHeight + TieRise + PlateDepth;
                var look = _lines.LookAt(line, first);
                var rail = RailCode(look);
                if (look.Mat && !line.Embedded)
                    for (var track = 0; track < line.Tracks; track++)
                        Mat(builder, line, first, last, line.TrackOffset(track));
                for (var track = 0; track < line.Tracks; track++)
                {
                    var o = line.TrackOffset(track);
                    foreach (var side in (int[])[-1, 1])
                    {
                        // A turnout's own rail is left out where it takes over (single track only, so track 0).
                        var cuts = line.TurnoutZones.Where(z => z.RailSide == side || z.RailSide == 0).Select(z => z.Rails)
                            .Concat(line.RailCuts.Where(c => c.Side == side).Select(c => (c.From, c.To))).ToList();
                        if (cuts.Count == 0)
                            Sweep(builder, line, first, last, RailProfile, _ => rail, (_, _, y) => y, o + side * railOffset, baseY);
                        else
                            foreach (var (from, to) in Pieces(line.S[first], line.S[last], cuts))
                                SweepLine(builder, line, from, to, o + side * railOffset, baseY, rail);
                    }

                    if (!line.Embedded)
                        Ties(ties, plates, line, first, last, o, railOffset, builder.Origin, track,
                            [.. _crossingCovers.GetValueOrDefault(line.Index) ?? [], .. _crossoverSkips.GetValueOrDefault(line.Index) ?? []],
                            _crossoverSpans.GetValueOrDefault(line.Index));
                }
            }
        }

        var (sortedTies, tieCells) = ByCell(ties);
        var (sortedPlates, plateCells) = ByCell(plates);
        var (indices, fades) = builder.Sorted();
        return new ChunkMesh([.. builder.Vertices], indices, fades, sortedTies, sortedPlates, tieCells, plateCells);
    }


    /// What's left of [from, to] once the cuts are taken out.
    private static List<(float From, float To)> Pieces(float from, float to, List<(float From, float To)> cuts)
    {
        var pieces = new List<(float, float)> { (from, to) };
        foreach (var (a, b) in cuts)
        {
            var next = new List<(float, float)>();
            foreach (var (p, q) in pieces)
            {
                if (b <= p || a >= q)
                {
                    next.Add((p, q));
                    continue;
                }

                if (a > p)
                    next.Add((p, a));
                if (b < q)
                    next.Add((b, q));
            }

            pieces = next;
        }

        return pieces.Where(p => p.Item2 - p.Item1 > 0.05f).ToList();
    }

    /// A centreline frame anywhere along a line: the point (relative to origin) and the horizontal right.
    private static (float3 Center, float3 Right) FrameAt(NetworkLine line, float s, float3 origin)
    {
        var leg = new Leg(line, 0, 1);
        var (x, z, y, _, _, rx, rz) = leg.At(s);
        return (new float3((float)(x - origin.X), y, (float)(z - origin.Z)), new float3(rx, 0f, rz));
    }

    /// A rail from one distance along a line to another, offset across it, the ends exactly where asked.
    private static void SweepLine(Builder builder, NetworkLine line, float from, float to, float offset, float rise, float rail)
    {
        var rings = new List<(float3, float3, float, float, (float, float)[])>();
        void Ring(float s)
        {
            var (center, right) = FrameAt(line, s, builder.Origin);
            rings.Add((center, right, s % Wrap, offset, RailProfile));
        }

        Ring(from);
        foreach (var s in line.S)
            if (s > from + 0.01f && s < to - 0.01f)
                Ring(s);
        Ring(to);
        SweepRings(builder, rings, rail, rise);
    }

    /// Sweeps a section through rings: each its centre (relative to the origin), right, distance along (for the
    /// texture), offset across, and section (all with the same number of points), rise above the centre.
    private static void SweepRings(Builder builder, List<(float3 Center, float3 Right, float V, float Offset, (float U, float Y)[] Section)> rings, float code, float rise) =>
        SweepRings(builder, rings, _ => code, (_, y) => y, rise);

    /// As above, code(edge) picking each edge's material and value(u, y) its Data.w.
    private static void SweepRings(Builder builder, List<(float3 Center, float3 Right, float V, float Offset, (float U, float Y)[] Section)> rings,
        Func<int, float> code, Func<float, float, float> value, float rise, bool smooth = false)
    {
        if (rings.Count < 2)
            return;
        var edges = rings[0].Section.Length - 1;
        var start = (uint)builder.Vertices.Count;
        foreach (var (center, right, v, offset, section) in rings)
        {
            for (var e = 0; e < edges; e++)
            {
                var (u0, y0) = section[e];
                var (u1, y1) = section[e + 1];
                var du = u1 - u0;
                var dy = y1 - y0;
                var len = MathF.Max(MathF.Sqrt(du * du + dy * dy), 1e-6f);
                var normal = right * (-dy / len) + new float3(0f, du / len, 0f);
                var (n0, n1) = smooth ? JoinNormals(section, e, right) : (normal, normal);
                builder.Add(center + right * (offset + u0) + new float3(0f, rise + y0, 0f), n0, new float4(offset + u0, v, code(e), value(u0, y0)));
                builder.Add(center + right * (offset + u1) + new float3(0f, rise + y1, 0f), n1, new float4(offset + u1, v, code(e), value(u1, y1)));
            }
        }

        var ring = (uint)(edges * 2);
        for (var p = 0; p < rings.Count - 1; p++)
        {
            for (var e = 0; e < edges; e++)
            {
                var a = start + (uint)p * ring + (uint)e * 2;
                builder.Quad(a, a + 1, a + ring, a + ring + 1);
            }
        }
    }

    private static readonly float RailRise = NetworkLine.BallastHeight + TieRise + PlateDepth;

    /// Rings along a leg from one distance to another about every step metres, offset across it by offset(s), with
    /// section(s).
    private static List<(float3, float3, float, float, (float, float)[])> LegRings(Leg leg, float from, float to, float step, float3 origin,
        Func<float, float> offset, Func<float, (float U, float Y)[]> section)
    {
        var rings = new List<(float3, float3, float, float, (float, float)[])>();
        var count = Math.Max(1, (int)MathF.Ceiling((to - from) / step));
        for (var k = 0; k <= count; k++)
        {
            var s = from + (to - from) * k / count;
            var (x, z, y, _, _, rx, rz) = leg.At(s);
            rings.Add((new float3((float)(x - origin.X), y, (float)(z - origin.Z)), new float3(rx, 0f, rz), leg.LineS(s) % Wrap, offset(s), section(s)));
        }

        return rings;
    }

    /// A turnout's fixed rails, swept along its routes: the closure rails from the blades' heels to the frog, each running
    /// on as a wing rail past the crossing (from where its gauge face comes within a flangeway of the other route's gauge
    /// line, it follows that line a flangeway off, flaring away at its end); the frog's two point rails, from where the gauge
    /// lines are the frog point's width apart, planed down to one V between the gauge lines until they're full rails at the
    /// crossing; and a guard rail inside each route's outer rail facing the frog, its ends flared in.
    private static void TurnoutRails(Builder builder, Turnout t)
    {
        var rail = Code(LineMaterial.Rail);
        var h = Turnout.RailOffset;
        var side = t.Side;
        var gauge = 2f * (h - RailHeadHalf);
        var (fn, fr) = (t.FrogNormal, t.FrogReverse);
        // How far apart the routes' centrelines are at a point on either: measured there, square to the other route, so the
        // wing rail beside each point rail always stands a flangeway off it (a distance along one route scaled to the other's
        // drifts on a curved diverging route, and the gap closes).
        float SpreadOn(float s) => t.SpreadAt(s);
        float SpreadOff(float s)
        {
            var (x, z, _, _, _, _, _) = t.Reverse.At(s);
            return Turnout.Offset(t.Normal, x, z) is { } at ? MathF.Max(0f, at.Offset * side) : t.SpreadAt(s * fn / fr);
        }
        float Wing(float spread, float past) => MathF.Max(0f, spread - gauge + Turnout.Flangeway) + 0.03f * MathF.Pow(MathF.Max(0f, past - 1f) / 0.5f, 2f);

        SweepRings(builder, LegRings(t.Normal, t.BladeLength, fn + 1.5f, 0.5f, builder.Origin,
            s => side * (h + Wing(SpreadOn(s), s - fn)), _ => RailProfile), rail, RailRise);
        SweepRings(builder, LegRings(t.Reverse, t.BladeLength, fr + 1.5f, 0.5f, builder.Origin,
            s => -side * (h + Wing(SpreadOff(s), s - fr)), _ => RailProfile), rail, RailRise);

        var point = t.BladeLength;
        while (point < fn && SpreadOn(point) < gauge + FrogPoint)
            point += 0.1f;
        (float U, float Y)[] Planed(float spread, int keep)
        {
            var k = Math.Clamp((spread - gauge) / (2f * RailHeadHalf), 0.05f, 1f);
            return [.. RailProfile.Select(p => (p.U * k + keep * RailHeadHalf * (1f - k), p.Y))];
        }

        SweepRings(builder, LegRings(t.Normal, point, fn + Turnout.FrogGapAfter, 0.2f, builder.Origin, _ => side * h, s => Planed(SpreadOn(s), -side)), rail, RailRise);
        SweepRings(builder, LegRings(t.Reverse, point * fr / fn, fr + Turnout.FrogGapAfter, 0.2f, builder.Origin, _ => -side * h, s => Planed(SpreadOff(s), side)), rail, RailRise);

        var half = Turnout.GuardLength * 0.5f;
        float Flare(float s, float centre) => 0.05f * MathF.Max(0f, (MathF.Abs(s - centre) - (half - 0.6f)) / 0.6f);
        var guard = RailProfile.Select(p => (p.U, p.Y * 0.92f)).ToArray();
        SweepRings(builder, LegRings(t.Normal, fn - half, fn + half, 0.3f, builder.Origin,
            s => -side * (h - Turnout.GuardOffset - Flare(s, fn)), _ => guard), rail, RailRise);
        SweepRings(builder, LegRings(t.Reverse, fr - half, fr + half, 0.3f, builder.Origin,
            s => side * (h - Turnout.GuardOffset - Flare(s, fr)), _ => guard), rail, RailRise);
    }

    /// The frog point's blunt tip: how far apart the gauge lines are where the point rails begin.
    private const float FrogPoint = 0.0127f;

    /// A blade's section t of the way from its tip (0) to its heel (1): planed thin and low at the tip, the full rail at
    /// the heel. away: which way (across) is its stock rail, which the planing keeps the blade's back to.
    private static (float U, float Y)[] BladeSection(float t, int away)
    {
        var thin = 0.3f + 0.7f * MathF.Sqrt(t);
        var low = 0.82f + 0.18f * t;
        return [.. RailProfile.Select(p => (p.U * thin + away * 0.0373f * (1f - thin), p.Y * low))];
    }

    /// A turnout's two blades with the switch at position (0 normal, 1 reverse): the straight blade inside the curved
    /// stock rail, closed against it for the normal route, and the curved blade inside the straight stock rail, closed
    /// for the reverse; each pivots at its heel, swinging Throw at its tip.
    private static void Blades(Builder builder, Turnout t, float position)
    {
        var rail = Code(LineMaterial.Rail);
        var h = Turnout.RailOffset;
        var side = t.Side;
        var length = t.BladeLength;
        SweepRings(builder, LegRings(t.Normal, 0f, length, 0.4f, builder.Origin,
            s => side * (h - (Turnout.Inset + Turnout.Throw * position) * (1f - s / length)), s => BladeSection(s / length, side)), rail, RailRise);
        SweepRings(builder, LegRings(t.Reverse, 0f, length, 0.4f, builder.Origin,
            s => -side * (h - (Turnout.Inset + Turnout.Throw * (1f - position)) * (1f - s / length)), s => BladeSection(s / length, -side)), rail, RailRise);
    }

    // --- The switch kit: parts from Blender, fitted to each switch's routes. ---

    private const float KitRailBase = TieRise + PlateDepth;

    /// Where the stretchers are along the blades, the machine across from its route, and the first stretcher's the rod goes to.
    private static readonly float[] Stretchers = [0.6f, 1.5f];
    private const float MachineOff = 0.85f;

    /// A point on a route, offset across it, on its ballast.
    private static float3 On(Leg leg, float s, float offset, float3 origin)
    {
        var (x, z, y, _, _, rx, rz) = leg.At(s);
        return new float3((float)(x + rx * offset - origin.X), y + NetworkLine.BallastHeight, (float)(z + rz * offset - origin.Z));
    }

    /// What doesn't move: the point machine, and the frog casting across the V the two routes' rails make.
    private static void KitFixed(Builder builder, Turnout t, Dictionary<string, Model.Part> parts)
    {
        if (parts.TryGetValue("Machine", out var machine))
            Stand(builder, t, machine, Code(LineMaterial.Concrete));
        if (parts.TryGetValue("FrogCasting", out var casting))
            Casting(builder, t, casting, Code(LineMaterial.Rail));
    }

    /// What moves with the blades at position (0 normal, 1 reverse): each stretcher between the two blades, and the throw
    /// rod from the machine to the first of them.
    private static void KitMoving(Builder builder, Turnout t, Dictionary<string, Model.Part> parts, float position)
    {
        var rail = Code(LineMaterial.Rail);
        var h = Turnout.RailOffset;
        var side = t.Side;
        float3 Blade(Leg leg, int across, float s, float opened) =>
            On(leg, s, across * (h - (Turnout.Inset + Turnout.Throw * opened) * (1f - s / t.BladeLength)), builder.Origin);

        foreach (var s in Stretchers)
            if (parts.TryGetValue("Stretcher", out var stretcher))
                Bar(builder, stretcher, rail, Blade(t.Normal, side, s, position), Blade(t.Reverse, -side, s, 1f - position));
        if (parts.TryGetValue("ThrowRod", out var rod))
            Bar(builder, rod, rail, On(t.Normal, Stretchers[0], -side * (h + MachineOff), builder.Origin), Blade(t.Normal, side, Stretchers[0], position));
    }

    private static float PaintOf(string name)
    {
        var at = Array.IndexOf(Paints, name[(name.IndexOf('_') + 1)..]);
        return Code(LineMaterial.Painted, Math.Max(at, 0));
    }


    /// A grade crossing's surface: one mesh (NetworkMeshes.CrossingMesh), placed.
    private static void CrossingSurface(Builder builder, PlacedAt placed)
    {
        if (placed.Deck?.Mesh is not { } mesh)
            return;
        var from = new float3((float)(placed.X - builder.Origin.X), 0f, (float)(placed.Z - builder.Origin.Z));
        var start = (uint)builder.Vertices.Count;
        for (var i = 0; i < mesh.Points.Length; i++)
            builder.Add(from + mesh.Points[i], mesh.Normals[i], mesh.Data[i]);
        foreach (var index in mesh.Indices)
            builder.Indices.Add(start + index);
    }

    /// A part stood as it is on a turnout's normal route: its across (model x) along the route's right, its along (model -z)
    /// as distance along the route, its up on the route's ballast, so it follows the track.
    private static void Stand(Builder builder, Turnout t, Model.Part part, float code)
    {
        var start = (uint)builder.Vertices.Count;
        foreach (var vertex in part.Vertices)
        {
            var p = vertex.Position;
            var (x, z, y, fx, fz, rx, rz) = t.Normal.At(MathF.Max(-p.Z, 0f));
            var (right, forward) = (new float3(rx, 0f, rz), new float3(fx, 0f, fz));
            var position = new float3((float)(x - builder.Origin.X), y + NetworkLine.BallastHeight + p.Y, (float)(z - builder.Origin.Z)) + right * p.X;
            var n = vertex.Normal;
            builder.Add(position, right * n.X + new float3(0f, n.Y, 0f) - forward * n.Z, new float4(p.X, t.Normal.LineS(MathF.Max(-p.Z, 0f)) % Wrap, code, p.Y - KitRailBase));
        }

        foreach (var index in part.Indices)
            builder.Indices.Add(start + index);
    }

    /// A part from -1 to 1 in model x, stretched from one point to the other; its y and z as they are.
    private static void Bar(Builder builder, Model.Part part, float code, float3 a, float3 b)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var length = MathF.Max(MathF.Sqrt(dx * dx + dz * dz), 1e-3f);
        var across = new float3(dx / length, 0f, dz / length);
        var forward = new float3(across.Z, 0f, -across.X);
        var start = (uint)builder.Vertices.Count;
        foreach (var vertex in part.Vertices)
        {
            var p = vertex.Position;
            var t = (p.X + 1f) * 0.5f;
            var position = a + (b - a) * t + new float3(0f, p.Y, 0f) - forward * p.Z;
            var n = vertex.Normal;
            builder.Add(position, across * n.X + new float3(0f, n.Y, 0f) - forward * n.Z, new float4(p.X, 0f, code, p.Y - KitRailBase));
        }

        foreach (var index in part.Indices)
            builder.Indices.Add(start + index);
    }

    /// The frog casting: its along (model -z) along the line between the two routes from the frog, its x from -1 to 1 across
    /// as wide as the rails on it have parted there, so it fits the frog's angle.
    private static void Casting(Builder builder, Turnout t, Model.Part part, float code)
    {
        var h = Turnout.RailOffset;
        var start = (uint)builder.Vertices.Count;
        foreach (var vertex in part.Vertices)
        {
            var p = vertex.Position;
            var l = -p.Z;
            var a = On(t.Normal, t.FrogNormal + l, t.Side * h, builder.Origin);
            var b = On(t.Reverse, t.FrogReverse + l, -t.Side * h, builder.Origin);
            var (_, _, _, _, _, nx, nz) = t.Normal.At(t.FrogNormal + l);
            var (_, _, _, _, _, ox, oz) = t.Reverse.At(t.FrogReverse + l);
            var (ax, az) = (nx + ox, nz + oz);
            var length = MathF.Max(MathF.Sqrt(ax * ax + az * az), 1e-3f);
            var across = new float3(ax / length, 0f, az / length);
            var forward = new float3(across.Z, 0f, -across.X);
            var middle = (a + b) * 0.5f;
            var (ex, ez) = (a.X - b.X, a.Z - b.Z);
            var width = CastingEdge + MathF.Sqrt(ex * ex + ez * ez) * 0.5f;
            var n = vertex.Normal;
            builder.Add(middle + across * (p.X * width) + new float3(0f, p.Y, 0f), across * n.X + new float3(0f, n.Y, 0f) - forward * n.Z,
                new float4(p.X * width, t.Normal.LineS(t.FrogNormal + l) % Wrap, code, p.Y - KitRailBase));
        }

        foreach (var index in part.Indices)
            builder.Indices.Add(start + index);
    }

    /// How far the frog casting reaches past the rails on it, either side.
    private const float CastingEdge = 0.16f;

    /// Parts sorted by the cell of the chunk they stand in, and where each cell's run starts.
    private static (TieInstance[] Sorted, int[] Starts) ByCell(List<TieInstance> parts)
    {
        static int CellOf(TieInstance part) =>
            Math.Clamp((int)(part.PositionRandom.X / CellSize), 0, Cells - 1) + Cells * Math.Clamp((int)(part.PositionRandom.Z / CellSize), 0, Cells - 1);

        var counts = new int[Cells * Cells + 1];
        foreach (var part in parts)
            counts[CellOf(part) + 1]++;
        for (var c = 1; c < counts.Length; c++)
            counts[c] += counts[c - 1];

        var sorted = new TieInstance[parts.Count];
        var next = (int[])counts.Clone();
        foreach (var part in parts)
            sorted[next[CellOf(part)]++] = part;
        return (sorted, counts);
    }

    /// Ties along a track, and a plate under each rail on each (turned round on the left rail, so both plates' field
    /// shoulders face outward).
    /// What a line's tie at s is under a turnout: a long timber if the line's that turnout's normal route, carried by the normal
    /// route's timber if it's the reverse route and that timber really is there there (the normal route may itself be giving way to
    /// another turnout's), or a plain tie of its own (null) otherwise. So a tie's only ever left out for one that exists.
    internal static TurnoutZone? TieZone(NetworkLine line, float s, int depth = 0)
    {
        TurnoutZone? normal = null;
        foreach (var zone in line.TurnoutZones)
        {
            if (s < zone.Timbers.From || s > zone.Timbers.To)
                continue;
            if (zone.Normal)
                normal ??= zone;
            else if (depth < 4 && Carried(zone, line, s, depth))
                return zone;
        }

        return normal;
    }

    private static bool Carried(TurnoutZone zone, NetworkLine line, float s, int depth)
    {
        var t = zone.Turnout;
        var (x, z, _, _, _, _, _) = t.Reverse.At(MathF.Abs(s - t.Reverse.Start));
        if (Turnout.Offset(t.Normal, x, z) is not { } at)
            return false;
        var along = t.Normal.LineS(at.S);
        return !t.Normal.Line.TieCuts.Any(c => along >= c.From && along <= c.To) && TieZone(t.Normal.Line, along, depth + 1) is { Normal: true } carrier && carrier.Turnout == t;
    }

    /// Crossovers: pairs of switches whose diverging routes are the same track, on normal routes running side by side
    /// within a couple of track spacings. The one with the lower node carries the timbers.
    private void FindCrossovers()
    {
        _crossoverSpans.Clear();
        _crossoverSkips.Clear();
        void Skip(NetworkLine line, float a, float b)
        {
            if (!_crossoverSkips.TryGetValue(line.Index, out var list))
                _crossoverSkips[line.Index] = list = [];
            list.Add((MathF.Min(a, b), MathF.Max(a, b)));
        }

        var turnouts = _lines.Turnouts;
        var switchNodes = turnouts.Select(t => t.Node).ToHashSet();
        foreach (var a in turnouts)
            foreach (var b in turnouts)
            {
                if (a.Node >= b.Node || a.Reverse.Line != b.Reverse.Line || a.Normal.Line == b.Normal.Line)
                    continue;
                // Facing each other along the crossover, on tracks running the same way close by.
                var (ha, hb) = (Turnout.Heading(a.Normal), Turnout.Heading(b.Normal));
                if (ha.X * hb.X + ha.Z * hb.Z > -0.98f)
                    continue;
                if (Turnout.Offset(a.Normal, b.X, b.Z) is not { } bOnA || Turnout.Offset(b.Normal, a.X, a.Z) is not { } aOnB)
                    continue;
                var apart = MathF.Abs(bOnA.Offset);
                if (apart < 2.5f || apart > 2.2f * NetworkLine.TrackSpacing || bOnA.S < 5f || aOnB.S < 5f)
                    continue;
                // The crossover between them must be just that: the two switch points on the one line, nothing between.
                var (sa, sb) = (a.Reverse.LineS(0f), b.Reverse.LineS(0f));
                var line = a.Reverse.Line;
                if (line.Nodes.Any(n => n.Node != a.Node && n.Node != b.Node && switchNodes.Contains(n.Node) && line.S[n.Point] > MathF.Min(sa, sb) + 0.5f && line.S[n.Point] < MathF.Max(sa, sb) - 0.5f))
                    continue;

                // Each switch keeps its own timbers, lengthening from its points towards its frog; only where the two
                // sets would run into each other (between the frogs, where the crossover track crosses the gap) do long
                // timbers span both tracks, the way crossovers are timbered (AREMA plans, and the model sets' crossover pieces).
                float Reach(Turnout t, float along) => (along >= 0f && along <= t.TimberEnd ? t.SpreadAt(along) : 0f) + TieLength * 0.5f;
                float? first = null, last = null;
                for (var u = 0f; u <= bOnA.S; u += 0.25f)
                {
                    var (x, z, _, _, _, _, _) = a.Normal.At(u);
                    if (Turnout.Offset(b.Normal, x, z) is not { } onB)
                        continue;
                    var gap = MathF.Abs(onB.Offset) - Reach(a, u) - Reach(b, onB.S);
                    if (gap < CrossoverTieGap)
                        (first, last) = (first ?? u, u);
                }

                if (first is not { } f0 || last is not { } f1)
                    continue;
                var (from, to) = (a.Normal.LineS(f0), a.Normal.LineS(f1));
                if (!_crossoverSpans.TryGetValue(a.Normal.Line.Index, out var spans))
                    _crossoverSpans[a.Normal.Line.Index] = spans = [];
                spans.Add((MathF.Min(from, to), MathF.Max(from, to), b.Normal, a.Side * a.Normal.Direction, a.Reverse));

                // The other track's own ties, and the crossover track's, give way to the long timbers over the same stretch.
                var ends = new List<float>();
                var crossing = new List<float>();
                foreach (var u in (ReadOnlySpan<float>)[f0, f1])
                {
                    var (x, z, _, _, _, _, _) = a.Normal.At(u);
                    if (Turnout.Offset(b.Normal, x, z) is { } onB)
                        ends.Add(b.Normal.LineS(onB.S));
                }

                for (var r = 0f; r <= a.Reverse.Length && r <= MathF.Abs(sb - sa) + 0.5f; r += 0.25f)
                {
                    var (x, z, _, _, _, _, _) = a.Reverse.At(r);
                    if (Turnout.Offset(a.Normal, x, z) is { } onA && onA.S >= f0 - TieSpacing && onA.S <= f1 + TieSpacing)
                        crossing.Add(a.Reverse.LineS(r));
                }

                if (ends.Count == 2)
                    Skip(b.Normal.Line, ends[0] - TieSpacing * 0.5f, ends[1] + TieSpacing * 0.5f);
                if (crossing.Count > 0)
                    Skip(line, crossing.Min(), crossing.Max());
            }
    }

    private static void Ties(List<TieInstance> ties, List<TieInstance> plates, NetworkLine line, int first, int last, float offset, float railOffset,
        float3 origin, int track, List<(float From, float To)>? covered = null, List<(float From, float To, Leg Other, int Across, Leg Crossover)>? spans = null)
    {
        var s = MathF.Ceiling(line.S[first] / TieSpacing) * TieSpacing;
        for (var p = first; p < last; p++)
        {
            var length = line.S[p + 1] - line.S[p];
            if (length <= 1e-4f)
                continue;

            var dx = (float)(line.X[p + 1] - line.X[p]);
            var dz = (float)(line.Z[p + 1] - line.Z[p]);
            var dy = line.Y[p + 1] - line.Y[p];
            var forward = MathEx.Normalize(new float3(dx, dy, dz));
            var right = MathEx.Normalize(new float3(-dz, 0f, dx));

            // The last segment of a span takes its end point too, so spans meeting at a point don't both lay a tie there.
            while (s < line.S[p + 1] || (p == last - 1 && s <= line.S[p + 1]))
            {
                var t = (s - line.S[p]) / length;
                var x = (float)(line.X[p] - origin.X + (line.X[p + 1] - line.X[p]) * t);
                var z = (float)(line.Z[p] - origin.Z + (line.Z[p + 1] - line.Z[p]) * t);
                var y = line.Y[p] + dy * t + NetworkLine.BallastHeight;
                var position = new float3(x, y, z) + right * offset;
                var random = MathEx.Hash((uint)line.Index * 7919u + (uint)track, (uint)MathF.Round(s / TieSpacing));
                var seat = position + new float3(0f, TieRise, 0f);

                // Through a turnout: the normal route's ties are long timbers reaching under the reverse route too,
                // with its plates; the reverse route lays none of its own.
                var zone = TieZone(line, s);
                if (zone is { Normal: false } || line.TieCuts.Any(c => s >= c.From && s <= c.To) || (covered?.Any(c => s >= c.From && s <= c.To) ?? false))
                {
                    s += TieSpacing;
                    continue;
                }

                if (spans?.FirstOrDefault(c => s >= c.From && s <= c.To) is { Other.Line: not null } span &&
                    Turnout.Offset(span.Other, line.X[p] + (line.X[p + 1] - line.X[p]) * t, line.Z[p] + (line.Z[p + 1] - line.Z[p]) * t) is { } other)
                {
                    // A crossover's timber, out under the other track's rails too.
                    var spread = MathF.Abs(other.Offset);
                    var across = right * span.Across;
                    ties.Add(new TieInstance(new float4(position + across * (spread * 0.5f), random), new float4(forward, (TieLength + spread) / TieLength)));
                    foreach (var u in (ReadOnlySpan<float>)[spread - railOffset, spread + railOffset])
                        plates.Add(new TieInstance(new float4(seat + across * u, random), new float4(u > spread ? forward * span.Across : -forward * span.Across, 0f)));
                    // And the crossover track's rails, where it's crossing between them (off the two tracks' own rails).
                    if (Turnout.Offset(span.Crossover, line.X[p] + (line.X[p + 1] - line.X[p]) * t, line.Z[p] + (line.Z[p + 1] - line.Z[p]) * t) is { } onCrossover)
                    {
                        var d = MathF.Abs(onCrossover.Offset);
                        foreach (var u in (ReadOnlySpan<float>)[d - railOffset, d + railOffset])
                            if (u > railOffset + 0.25f && u < spread - railOffset - 0.25f)
                                plates.Add(new TieInstance(new float4(seat + across * u, random), new float4(u > d ? forward * span.Across : -forward * span.Across, 0f)));
                    }
                }
                else if (zone?.Turnout is { } timbered)
                {
                    var spread = timbered.SpreadAt(MathF.Abs(s - timbered.Normal.Start));
                    var across = right * (timbered.Side * timbered.Normal.Direction);
                    ties.Add(new TieInstance(new float4(position + across * (spread * 0.5f), random), new float4(forward, (TieLength + spread) / TieLength)));
                    foreach (var u in (ReadOnlySpan<float>)[spread - railOffset, spread + railOffset])
                        if (MathF.Abs(u - railOffset) > 0.25f && MathF.Abs(u + railOffset) > 0.25f)
                            plates.Add(new TieInstance(new float4(seat + across * u, random), new float4(u > spread ? forward * (timbered.Side * timbered.Normal.Direction) : -forward * (timbered.Side * timbered.Normal.Direction), 0f)));
                }
                else
                    ties.Add(new TieInstance(new float4(position, random), new float4(forward, 0f)));

                plates.Add(new TieInstance(new float4(seat + right * railOffset, random), new float4(forward, 0f)));
                plates.Add(new TieInstance(new float4(seat - right * railOffset, random), new float4(-forward, 0f)));
                s += TieSpacing;
            }
        }
    }
}
