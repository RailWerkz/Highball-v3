using System.Numerics;
using System.Runtime.InteropServices;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The chain link fences, drawn a piece at a time (FenceLine.Build): their pipes round near the camera and into the sun's shadows; past
/// where a pipe's only a few pixels wide, as ribbons, and with them the mesh, both blended over the world by how much of each pixel
/// their metal covers (fence.frag). A gate's leaves are swung where they're drawn, so nothing's built again as one is (Swing). Their fittings are drawn as copies, as near as the round pipes are (FenceFittings).
public sealed class FenceMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres: fence.frag's Reach, kept the same), how far into the shadows, and how far
    /// their signs are.
    public const float DrawReach = 2000f;
    private const float ShadowReach = 400f, SignReach = 600f;

    /// How wide a pipe is on screen, in pixels, where its ribbon takes over from it (fence.glsl's RoundPixels, kept the same).
    private const float RoundPixels = 3f;

    /// What's drawn of a piece of fence: its vertices in metres from Corner (the route's), or, a gate's leaf's, from where it swings.
    private sealed record Piece(Mesh Round, Mesh Thin, BufferEx Copies, (int Kind, int Count)[] Counts, double3 Corner, double3 Middle, float Radius, float Widest, FenceColor Color, Leaf? Leaf = null)
    {
        /// How it's turned where it hangs (fence.glsl's Turned), and its colour.
        public float4 Look => new((float)Math.Cos(Leaf?.Angle ?? 0.0), (float)Math.Sin(Leaf?.Angle ?? 0.0), (float)Color, 0f);
    }

    /// A gate's leaf: which gate's it is, how it was built, its fittings as it's swung, and how far round it is now (radians).
    private sealed class Leaf(int fence, FenceGate gate, BuiltLeaf built, BufferEx swung)
    {
        public readonly int Fence = fence;
        public readonly FenceGate Gate = gate;
        public readonly BuiltLeaf Built = built;
        public readonly BufferEx Swung = swung;
        public double Angle;
        public bool Shut => Math.Abs(Angle) < 0.02;
    }

    /// How fast a gate's leaves are swung, and how fast one's knocked open (radians a second).
    private const double SwingSpeed = 0.45, KnockSpeed = 4.0;

    /// Those drawn, by their fence, which piece of it, and which part of that: 0 what stands still, then a gate's leaves.
    private readonly Dictionary<(int Id, int Part, int Leaf), Piece> _pieces = [];
    private readonly List<(float Far, Piece Piece, float3 Offset)> _seen = [];

    private (Mesh Mesh, (int First, int Count)[] Ranges)? _fittings;
    private readonly KeptTextures<string> _textures = new("fence textures");
    private KeptTexture? _steel;
    private Dictionary<GateSign, List<(KeptTexture Texture, Mesh Mesh)>>? _signs;

    /// The galvanized steel the lineside's ladders have too.
    private static ModelMaps.Maps Steel() => ModelMaps.Painted(ContentPath.Get("Meshes/Signals/Textures/sig_galv_tile.png"));

    /// How each gate in the game stands now (its fence, its number); none in the editor: as it's set to when the route starts.
    public Func<int, int, GateStands>? StandsOf { get; set; }

    /// The gate the pointer's over (drawn outlined), if there is one.
    public (int Fence, int Gate)? Hovered { get; set; }

    /// A pixel, as an angle.
    public float PixelAngle { get; set; } = 0.001f;

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The textures read here and now, if they aren't yet: before the first piece built is set (off the main thread).
    public void Prepare()
    {
        _textures.Read("steel", Steel);
        foreach (var group in GateSigns.All.Values.SelectMany(g => g))
            _textures.Read(group.Look.Name, group.Read);
    }

    /// A piece built again (from its posts; in metres from a corner of its tile's), in place of what it had.
    public void Set(int id, int part, FencePiece piece, Tile tile, BuiltFence built)
    {
        Remove(id, part);
        _steel ??= _textures.Of("steel", Steel);
        var posts = piece.Posts;
        var up = new FenceSize(piece.Feet).ThickTop + (piece.Barbed ? 0.5 : 0.1);
        var least = new double3(posts.Min(p => p.X), posts.Min(p => p.Y), posts.Min(p => p.Z));
        var most = new double3(posts.Max(p => p.X), Math.Max(posts.Max(p => p.Y) + up, piece.Gate is null ? double.MinValue : piece.Foot + up), posts.Max(p => p.Z));
        var across = most - least;
        var widest = (float)posts.Max(p => p.Radius) * 2f;
        _pieces[(id, part, 0)] = Made(built, new double3(tile.I * Tiles.Size, 0.0, -tile.J * Tiles.Size), (least + most) * 0.5,
            Math.Sqrt(across.X * across.X + across.Y * across.Y + across.Z * across.Z) * 0.5 + 0.5, null);
        foreach (var (leaf, n) in built.Leaves.Select((leaf, n) => (leaf, n)))
        {
            var held = new Leaf(id, piece.Gate!, leaf, Uploaded(leaf.Swung.Copies));
            held.Angle = Wanted(held);
            var tall = leaf.Top - leaf.Foot;
            _pieces[(id, part, n + 1)] = Made(leaf.Built, new double3(leaf.Pivot.X, 0.0, leaf.Pivot.Z), new double3(leaf.Pivot.X, leaf.Foot + tall * 0.5, leaf.Pivot.Z),
                Math.Sqrt(leaf.Long * leaf.Long + tall * tall * 0.25) + 0.5, held);
        }

        Version++;

        Piece Made(BuiltFence of, double3 corner, double3 middle, double radius, Leaf? leaf) => new(
            Mesh.Create<TrackVertex>(of.Round, TrackVertex.Layout, of.RoundIndices, later: true, name: "fence.pipes"),
            Mesh.Create<TrackVertex>(of.Thin, TrackVertex.Layout, of.ThinIndices, later: true, name: "fence.mesh"),
            Uploaded(of.Fittings.Copies), of.Fittings.Counts, corner, middle, (float)radius, widest, piece.Color, leaf);

        static BufferEx Uploaded(FenceCopy[] copies) => Buffers.UploadLater(MemoryMarshal.AsBytes<FenceCopy>(copies), VkBufferUsageFlags.VertexBufferBit, "fence.copies");
    }

    public void Remove(int id, int part)
    {
        for (var leaf = 0; leaf <= 2 && _pieces.Remove((id, part, leaf), out var was); leaf++)
        {
            LetGo(was);
            Version++;
        }
    }

    private static void LetGo(Piece piece)
    {
        piece.Round.Dispose();
        piece.Thin.Dispose();
        var (copies, swung) = (piece.Copies, piece.Leaf?.Swung);
        Gpu.Defer(() =>
        {
            copies.Dispose();
            swung?.Dispose();
        });
    }

    private GateStands Stands(Leaf leaf) => StandsOf?.Invoke(leaf.Fence, leaf.Gate.Number) ?? (leaf.Gate.Open ? GateStands.Open : GateStands.Shut);

    private double Wanted(Leaf leaf) => GateLine.Turned(Stands(leaf), leaf.Gate.Left, leaf.Built.Hand);

    /// Once a frame (so many seconds on from the last): each gate's leaves swung on toward how it stands now; at once in the editor.
    public void Swing(float seconds)
    {
        foreach (var piece in _pieces.Values)
            if (piece.Leaf is { } leaf && Wanted(leaf) is var to && leaf.Angle != to)
            {
                var most = StandsOf is null ? double.MaxValue : seconds * (Stands(leaf) is GateStands.KnockedLeft or GateStands.KnockedRight ? KnockSpeed : SwingSpeed);
                leaf.Angle += Math.Clamp(to - leaf.Angle, -most, most);
            }
    }

    /// The gate a ray from the camera meets first, a leaf of it as it's hung now, within reach, and how far along that is.
    public (int Fence, int Gate, double Along)? Under(Tile origin, double cx, double cy, double cz, (double X, double Y, double Z) ray, double reach)
    {
        (int, int, double)? best = null;
        foreach (var piece in _pieces.Values)
        {
            if (piece.Leaf is not { } leaf || Offset(piece, origin, cx, cy, cz) is var o && o.X * o.X + o.Z * o.Z > (reach + leaf.Built.Long) * (reach + leaf.Built.Long))
                continue;
            var (cos, sin, w) = (Math.Cos(leaf.Angle), Math.Sin(leaf.Angle), leaf.Built.Way);
            var (wx, wz) = (w.X * cos + w.Z * sin, w.Z * cos - w.X * sin);
            var facing = ray.X * wz - ray.Z * wx;
            if (Math.Abs(facing) < 1e-6)
                continue;
            var along = (o.X * wz - o.Z * wx) / facing;
            var (x, y) = ((ray.X * along - o.X) * wx + (ray.Z * along - o.Z) * wz, ray.Y * along - o.Y);
            if (along > 0.0 && along <= reach && x >= 0.0 && x <= leaf.Built.Long && y >= leaf.Built.Foot && y <= leaf.Built.Top && (best is null || along < best.Value.Item3))
                best = (leaf.Fence, leaf.Gate.Number, along);
        }

        return best;
    }

    private static float3 Offset(Piece piece, Tile origin, double cx, double cy, double cz) =>
        new((float)(piece.Corner.X - origin.I * Tiles.Size - cx), (float)-cy, (float)(piece.Corner.Z + origin.J * Tiles.Size - cz));

    /// How far off a pipe so wide is still drawn round.
    private float RoundReach(float wide) => wide / (RoundPixels * PixelAngle);

    /// The widest pipe there is.
    private float Widest => _pieces.Count == 0 ? 0f : _pieces.Values.Max(p => p.Widest);

    /// The pieces in reach and seen, furthest first, each with its tile's corner from the camera.
    private List<(float Far, Piece Piece, float3 Offset)> Seen(Tile origin, double cx, double cy, double cz, float reach, Func<float3, float, bool> sees)
    {
        _seen.Clear();
        foreach (var piece in _pieces.Values)
        {
            var middle = new float3((float)(piece.Middle.X - origin.I * Tiles.Size - cx), (float)(piece.Middle.Y - cy), (float)(piece.Middle.Z + origin.J * Tiles.Size - cz));
            var far = middle.Length() - piece.Radius;
            if (far <= reach && sees(middle, piece.Radius))
                _seen.Add((far, piece, Offset(piece, origin, cx, cy, cz)));
        }

        _seen.Sort((a, b) => b.Far.CompareTo(a.Far));
        return _seen;
    }

    /// Draws the round pipes near enough to be (push each one's offset, and its Look), with their steel bound for the fittings after them.
    public void DrawRound(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, float4> push)
    {
        if (_pieces.Count == 0 || _steel?.Bind(cmd, layout) != true)
            return;
        foreach (var (far, piece, offset) in Seen(origin, cx, cy, cz, RoundReach(Widest), view.Sees))
        {
            if (far > RoundReach(piece.Widest))
                continue;
            push(offset, piece.Look);
            piece.Round.Draw(cmd);
        }
    }

    /// Draws the fittings on those (the ties only where their wire's wide enough to see: fence_fitting.vert).
    public void DrawFittings(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, float4> push)
    {
        var tied = (float)FenceLine.WireRadius * 2f / (0.9f * PixelAngle);
        foreach (var (far, piece, offset) in Seen(origin, cx, cy, cz, RoundReach(Widest), view.Sees))
        {
            if (far > RoundReach(piece.Widest))
                continue;
            var (mesh, ranges) = _fittings ??= FenceFittings.Create();
            push(offset, piece.Look);
            var (copies, counts) = piece.Leaf is { Shut: false } leaf ? (leaf.Swung, leaf.Built.Swung.Counts) : (piece.Copies, piece.Counts);
            var first = 0;
            foreach (var (kind, count) in counts)
            {
                if (far < tied || kind < FenceFittings.Ties)
                    mesh.DrawInstancesRange(cmd, copies, (long)first * Marshal.SizeOf<FenceCopy>(), count, ranges[kind].First, ranges[kind].Count);
                first += count;
            }
        }
    }

    /// Draws the far pipes and the mesh, over the world.
    public void DrawThin(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, float4> push)
    {
        foreach (var (_, piece, offset) in Seen(origin, cx, cy, cz, DrawReach, view.Sees))
        {
            push(offset, piece.Look);
            piece.Thin.Draw(cmd);
        }
    }

    /// Draws the gates' signs, with the turned models' pipeline bound (DerailMeshes.Draw).
    public void DrawSigns(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, Quaternion> push)
    {
        foreach (var (_, piece, offset) in Seen(origin, cx, cy, cz, SignReach, view.Sees))
            foreach (var (meshes, at, turn) in SignsOn(piece, offset))
            {
                push(at, turn);
                foreach (var (texture, mesh) in meshes)
                    if (texture.Bind(cmd, layout))
                        mesh.Draw(cmd);
            }
    }

    private IEnumerable<(List<(KeptTexture Texture, Mesh Mesh)> Meshes, float3 At, Quaternion Turn)> SignsOn(Piece piece, float3 offset)
    {
        if (piece.Leaf is not { } leaf)
            yield break;
        _signs ??= GateSigns.All.ToDictionary(s => s.Key, s => s.Value.Select(g =>
            (_textures.Of(g.Look.Name, g.Read), Mesh.Create<TrackVertex>(g.Vertices, TrackVertex.Layout, g.Indices, later: true, name: "fence.sign"))).ToList());
        var (cos, sin) = (Math.Cos(leaf.Angle), Math.Sin(leaf.Angle));
        foreach (var (sign, at, turn) in leaf.Built.Signs)
            if (_signs.TryGetValue(sign, out var meshes))
                yield return (meshes, offset + new float3((float)(at.X * cos + at.Z * sin), (float)at.Y, (float)(at.Z * cos - at.X * sin)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(turn + leaf.Angle)));
    }

    /// Draws the pipes that stand still into the sun's shadows, those that could shade the cascade.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (_, piece, offset) in Seen(origin, cx, cy, cz, ShadowReach, inCascade))
        {
            if (piece.Leaf is not null)
                continue;
            push(offset);
            piece.Round.Draw(cmd);
        }
    }

    /// Draws the gates' leaves and signs into them, with the vehicles' casters' pipeline bound.
    public void DrawLeafCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        foreach (var (_, piece, offset) in Seen(origin, cx, cy, cz, ShadowReach, inCascade))
        {
            if (piece.Leaf is not { } leaf)
                continue;
            push(new float4(offset, 1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)leaf.Angle));
            piece.Round.Draw(cmd);
            foreach (var (meshes, at, turn) in SignsOn(piece, offset))
            {
                push(new float4(at, 1f), turn);
                foreach (var (_, mesh) in meshes)
                    mesh.Draw(cmd);
            }
        }
    }

    /// Draws the hovered gate's leaves into the outline's mask (VehicleOutline.Record), and where they lie from the camera.
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        (float3 Min, float3 Max)? all = null;
        foreach (var piece in _pieces.Values)
        {
            if (piece.Leaf is not { } leaf || (leaf.Fence, leaf.Gate.Number) != Hovered)
                continue;
            var offset = Offset(piece, origin, cx, cy, cz);
            push(new float4(offset, 1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)leaf.Angle));
            piece.Round.Draw(cmd);
            var (middle, reach) = (offset + new float3(0f, (float)piece.Middle.Y, 0f), new float3(piece.Radius, piece.Radius, piece.Radius));
            var (min, max) = (middle - reach, middle + reach);
            all = all is var (a, b) ? (float3.Min(a, min), float3.Max(b, max)) : (min, max);
        }

        return all;
    }

    public void Dispose()
    {
        foreach (var piece in _pieces.Values)
            LetGo(piece);
        _fittings?.Mesh.Dispose();
        foreach (var (_, mesh) in _signs?.Values.SelectMany(s => s) ?? [])
            mesh.Dispose();
        _textures.Dispose();
        _pieces.Clear();
    }
}
