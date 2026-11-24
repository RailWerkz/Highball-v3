using System.Runtime.InteropServices;
using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// The route's lines drawn on the ground, one mesh per cell near the camera: track laid by hand bright, mapped track
/// (what's still to be laid) dim, roads grey, switches and diamonds marked. A cell's mesh is made again only when its cell
/// changed (cells are never changed in place, so a different object means an edit) or the ground under it arrived.
///
/// Each line through its points as v2 kept them: what's drawn until the finished track (TrackWork) is ready; once it is, only the
/// line picked (PickedOnly), over it.
public sealed class TrackLines : IDisposable
{
    public float Reach = 7000f;

    /// Only the picked line's drawn (the finished track's there).
    public bool PickedOnly
    {
        get => _pickedOnly;
        set
        {
            if (_pickedOnly == value)
                return;
            _pickedOnly = value;
            _paint++;
        }
    }

    private bool _pickedOnly;
    private Func<long, bool>? _built;

    private sealed class CellMesh
    {
        public required RouteCell Cell;
        public required int TerrainVersion;
        public required bool MissingGround;
        public required int Paint;
        public Mesh? Mesh;
    }

    private readonly Dictionary<CellKey, CellMesh> _meshes = [];

    public static readonly float4 Laid = new(1.00f, 0.62f, 0.12f, 2f);
    public static readonly float4 Mapped = new(0.36f, 0.55f, 0.85f, 2f);
    public static readonly float4 Road = new(0.30f, 0.30f, 0.32f, 1f);
    public static readonly float4 SwitchMark = new(1.0f, 0.95f, 0.35f, 2f);
    public static readonly float4 CrossingMark = new(0.95f, 0.35f, 0.85f, 2f);
    public static readonly float4 Picked = new(0.3f, 1.0f, 0.6f, 2f);

    public IEnumerable<(CellKey Key, Mesh Mesh)> Meshes => _meshes.Where(m => m.Value.Mesh is not null).Select(m => (m.Key, m.Value.Mesh!));

    public int CellsDrawn => _meshes.Count(m => m.Value.Mesh is not null);

    /// Brings the meshes up to date with the route round the camera. At most a few made a frame, nearest first.
    /// built: whether a way's in the finished track (null: there's no finished track yet). Once there is, only ways that aren't
    /// (laid since) are drawn here.
    public void Update(RouteState route, GroundSource terrain, double east, double north, long picked, Func<long, bool>? built = null)
    {
        _built = built;
        var size = route.Info.CellSize;
        var near = route.Cells.Values.Where(c => !c.Key.IsLoose && Distance(c.Key, size, east, north) <= Reach).ToDictionary(c => c.Key);

        foreach (var key in _meshes.Keys.Where(k => !near.ContainsKey(k)).ToList())
            Drop(key);

        var made = 0;
        foreach (var cell in near.Values.OrderBy(c => Distance(c.Key, size, east, north)))
        {
            if (_meshes.TryGetValue(cell.Key, out var have) && ReferenceEquals(have.Cell, cell) && !(have.MissingGround && have.TerrainVersion != terrain.Version) && have.Paint == _paint)
                continue;
            if (made++ >= 8)
                break;
            Drop(cell.Key);
            var (mesh, missing) = Build(route, cell, terrain, picked, _pickedOnly ? _built : null);
            _meshes[cell.Key] = new CellMesh { Cell = cell, TerrainVersion = terrain.Version, MissingGround = missing, Paint = _paint, Mesh = mesh };
        }

    }

    /// Bumped when every mesh is to be made again; a mesh made before is, in its turn (a few a frame).
    private int _paint;

    /// Makes every mesh again (the picked line changed colour, or the finished track did).
    public void Repaint() => _paint++;

    private static double Distance(CellKey key, double size, double east, double north)
    {
        var dx = Math.Max(0.0, Math.Max(key.I * size - east, east - (key.I + 1) * size));
        var dy = Math.Max(0.0, Math.Max(key.J * size - north, north - (key.J + 1) * size));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void Drop(CellKey key)
    {
        if (_meshes.Remove(key, out var old) && old.Mesh is { } mesh)
            Gpu.Defer(mesh.Dispose);
    }

    /// The cell's origin in world metres (its south-west corner: x east, z south).
    public static (double X, double Z) Origin(CellKey key, double size) => (key.I * size, -key.J * size);

    private static (Mesh?, bool MissingGround) Build(RouteState route, RouteCell cell, GroundSource terrain, long picked, Func<long, bool>? built)
    {
        var size = route.Info.CellSize;
        var (ox, oz) = Origin(cell.Key, size);
        var vertices = new List<EditorVertex>();
        var indices = new List<uint>();
        var missing = false;

        float Ground(double east, double north)
        {
            var h = terrain.HeightAt(east, -north);
            if (!float.IsNaN(h))
                return h;
            // Ground that's coming (built, not loaded yet): made again when it arrives. None ever built: the land's level.
            if (terrain.IsBuilt(east, north))
                missing = true;
            return terrain.Fallback;
        }

        void Quad(float3 a, float3 b, float3 c, float3 d, float4 color)
        {
            var at = (uint)vertices.Count;
            var up = new float3(0f, 1f, 0f);
            vertices.Add(new EditorVertex(a, up, color));
            vertices.Add(new EditorVertex(b, up, color));
            vertices.Add(new EditorVertex(c, up, color));
            vertices.Add(new EditorVertex(d, up, color));
            indices.AddRange([at, at + 1, at + 2, at + 2, at + 1, at + 3]);
        }

        foreach (var way in cell.Ways.Values)
        {
            if (built is not null && built(way.Id))
                continue;
            var count = Math.Min(way.Lat.Length, way.Lon.Length);
            if (count < 2)
                continue;
            var (color, width, lift) = Style(way);
            if (way.Id == picked)
                (color, width) = (Picked, width + 1.5f);

            // Its points, and more every few metres between them, each on the ground, so it follows the land between its points.
            var points = new List<float3>();
            RoutePoint? last = null;
            for (var i = 0; i < count; i++)
            {
                var p = route.Projection.Forward(new GeoPoint(way.Lat[i], way.Lon[i]));
                if (last is { } q)
                {
                    var steps = Math.Clamp((int)(Math.Sqrt((p.East - q.East) * (p.East - q.East) + (p.North - q.North) * (p.North - q.North)) / 8.0), 1, 500);
                    for (var k = 1; k < steps; k++)
                    {
                        var t = k / (double)steps;
                        var (e, n) = (q.East + (p.East - q.East) * t, q.North + (p.North - q.North) * t);
                        points.Add(new float3((float)(e - ox), Ground(e, n) + lift, (float)(-n - oz)));
                    }
                }

                points.Add(new float3((float)(p.East - ox), Ground(p.East, p.North) + lift, (float)(-p.North - oz)));
                last = p;
            }

            for (var i = 0; i + 1 < points.Count; i++)
            {
                var (a, b) = (points[i], points[i + 1]);
                var dx = b.X - a.X;
                var dz = b.Z - a.Z;
                var length = MathF.Sqrt(dx * dx + dz * dz);
                if (length < 1e-3f)
                    continue;
                var side = new float3(-dz / length * width * 0.5f, 0f, dx / length * width * 0.5f);
                Quad(a - side, a + side, b - side, b + side, color);
            }
        }

        foreach (var node in built is not null ? [] : cell.Nodes.Values)
        {
            var p = route.Projection.Forward(new GeoPoint(node.Lat, node.Lon));
            var centre = new float3((float)(p.East - ox), Ground(p.East, p.North) + 0.6f, (float)(-p.North - oz));
            var crossing = node.Tags.TryGetValue("railway", out var kind) && kind == "railway_crossing";
            var r = crossing ? 3.5f : 3f;
            Quad(centre + new float3(0f, 0f, -r), centre + new float3(-r, 0f, 0f), centre + new float3(r, 0f, 0f), centre + new float3(0f, 0f, r), crossing ? CrossingMark : SwitchMark);
        }

        if (indices.Count == 0)
            return (null, missing);
        return (Mesh.Create<EditorVertex>(vertices.ToArray(), EditorVertex.Layout, indices.ToArray()), missing);
    }

    /// How a line's drawn: colour, width in metres, and how far above the ground.
    public static (float4 Color, float Width, float Lift) Style(Way way)
    {
        if (way.Rail)
            return way.Id < 0 || way.Tags.ContainsKey("highball:exact") ? (Laid, 3.2f, 0.45f) : (Mapped, 2.2f, 0.35f);

        var lanes = way.Tags.TryGetValue("lanes", out var l) && int.TryParse(l, out var n) ? Math.Clamp(n, 1, 8) : 2;
        var highway = way.Tags.GetValueOrDefault("highway", "");
        var width = highway switch
        {
            "motorway" or "trunk" => 3.6f * Math.Max(lanes, 2),
            "primary" or "secondary" => 3.4f * lanes,
            "service" or "track" => 3.5f,
            _ => 3.2f * lanes,
        };
        return (Road, width, 0.2f);
    }

    public void Dispose()
    {
        foreach (var key in _meshes.Keys.ToList())
            Drop(key);
    }
}

/// A vertex of the editor's lines: where, which way the surface faces, its colour (alpha over 1: not shaded).
[StructLayout(LayoutKind.Sequential)]
public readonly struct EditorVertex(float3 position, float3 normal, float4 color)
{
    public readonly float3 Position = position;
    public readonly float3 Normal = normal;
    public readonly float4 Color = color;

    public const int Stride = 40;

    public static readonly VertexAttribute[] Layout = [new(0, 3, 0), new(1, 3, 12), new(2, 4, 24)];
}
