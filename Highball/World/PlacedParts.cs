using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The vehicles placed, and the props with options (ModelKinds.PartsOf), drawn as copies of the parts they're made of (PartModels): each tile
/// a short list of where they are, in one buffer, each part's together, and those of them near one another together (Cell), so each such
/// bunch is drawn at the level of detail it's seen at, or not at all. A tile changed is only its list made again; what was drawn there
/// stays until every part it has now is in.
public sealed class PlacedParts(PartModels parts, float reach) : IDisposable
{
    /// How big a square's vehicles are bunched together (metres).
    private const double Cell = 128.0;

    /// How much coarser the sun's shadows may be drawn, and the nearest a bunch is taken to be for its level of detail (metres).
    private const float ShadowSlack = 4f, NearestDetail = 0.5f;

    /// A part's copies near one another: which of the tile's, and the ball round them (metres from the tile's corner).
    private readonly record struct Bunch(int First, int Count, float3 Middle, float Radius);

    /// What's drawn of a tile: its copies, each part's bunches of them (one of a model painted several ways after another), and the ball
    /// round them all; Lit: those with lamps, where each is (metres from the tile's corner) and the way it faces.
    private sealed record Drawn(BufferEx Copies, Bunch[] Bunches, (PartModels.Dressed Part, int First, int Count)[] Parts, float3 Middle, float Radius,
        (PartModels.Model Model, float3 At, (double X, double Z) Way)[] Lit);

    private sealed class InTile
    {
        public required List<RouteObject> Placed;
        public Drawn? Now;

        /// What it's to be drawn as, till its parts are in: each copy's part, where it goes and the way it faces.
        public List<(PartModels.Dressed Part, float3 At, (double X, double Z) Way)>? Due;
    }

    private readonly Dictionary<Tile, InTile> _tiles = [];

    /// The bunches of a part to draw now, and how near each is.
    private readonly List<(int First, int Count, float Near)> _seen = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// Those to draw in the tiles given, in place of those there before.
    public void Set(IEnumerable<RouteObject> placed, IReadOnlySet<Tile> only)
    {
        var byTile = placed.Where(o => only.Contains(o.Tile)).GroupBy(o => o.Tile).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToList());
        foreach (var tile in only)
        {
            if (!byTile.TryGetValue(tile, out var here))
            {
                if (_tiles.Remove(tile, out var gone))
                    Free(gone);
                continue;
            }

            if (!_tiles.TryGetValue(tile, out var its))
                _tiles[tile] = its = new InTile { Placed = [] };
            if (its.Placed.SequenceEqual(here))
                continue;
            var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
            its.Placed = here;
            its.Due = [];
            foreach (var o in here)
            {
                var way = TrackNetwork.WayOf(o.Heading);
                foreach (var part in ModelKinds.PartsOf(o) ?? [])
                    its.Due.Add((parts.Of(part), new float3((float)(o.X - x0 + way.Z * part.At.X + way.X * part.At.Z), (float)o.Y + part.At.Y,
                        (float)(o.Z - z0 - way.X * part.At.X + way.Z * part.At.Z)), way));
            }
        }
    }

    /// Once a frame: each tile whose parts are all in now drawn as it's to be.
    public void TakeIn()
    {
        foreach (var its in _tiles.Values)
        {
            foreach (var (part, _, _) in its.Now?.Parts ?? [])
                PartModels.Keep(part);
            if (its.Due is not { } due)
                continue;
            foreach (var (part, _, _) in due)
                PartModels.Keep(part);
            if (!due.TrueForAll(d => d.Part.Ready))
                continue;
            Free(its);
            (its.Now, its.Due) = (due.Count > 0 ? Listed(due) : null, null);
        }
    }

    private static Drawn Listed(List<(PartModels.Dressed Part, float3 At, (double X, double Z) Way)> due)
    {
        static (int, int) CellOf(float3 at) => ((int)Math.Floor(at.X / Cell), (int)Math.Floor(at.Z / Cell));
        var copies = new List<TieInstance>(due.Count);
        var bunches = new List<Bunch>();
        var parts = new List<(PartModels.Dressed, int, int)>();
        foreach (var part in due.GroupBy(d => d.Part).OrderBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Key, StringComparer.OrdinalIgnoreCase))
        {
            var first = bunches.Count;
            foreach (var bunch in part.GroupBy(d => CellOf(d.At)).OrderBy(g => g.Key))
            {
                var (low, high) = Box(bunch.Select(b => b.At));
                bunches.Add(new Bunch(copies.Count, bunch.Count(), (low + high) * 0.5f, Length(high - low) * 0.5f + part.Key.Model!.Reach));
                copies.AddRange(bunch.Select(b => TieInstance.At(b.At, b.Way)));
            }

            parts.Add((part.Key, first, bunches.Count - first));
        }

        var (least, most) = Box(bunches.Select(b => b.Middle));
        var middle = (least + most) * 0.5f;
        return new Drawn(Buffers.UploadLater(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(copies)), VkBufferUsageFlags.VertexBufferBit, "parts.copies"), [.. bunches], [.. parts],
            middle, bunches.Max(b => Length(b.Middle - middle) + b.Radius), [.. due.Where(d => d.Part.Model!.Lamps.Count > 0).Select(d => (d.Part.Model!, d.At, d.Way))]);
    }

    /// Those drawn that have lamps: the lamps, where the model is (the world's metres) and the way it faces.
    internal IEnumerable<(IReadOnlyList<BuildingMeshes.BuildingLamp> Lamps, double X, double Y, double Z, (double X, double Z) Way)> Lit()
    {
        foreach (var (tile, its) in _tiles)
            foreach (var (model, at, way) in its.Now?.Lit ?? [])
                yield return (model.Lamps, tile.I * Tiles.Size + at.X, at.Y, -tile.J * Tiles.Size + at.Z, way);
    }

    private static (float3 Low, float3 High) Box(IEnumerable<float3> points) =>
        points.Aggregate((Low: new float3(float.MaxValue, float.MaxValue, float.MaxValue), High: new float3(float.MinValue, float.MinValue, float.MinValue)),
            (box, p) => (float3.Min(box.Low, p), float3.Max(box.High, p)));

    private static float Length(float3 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private void Free(InTile its)
    {
        if (its.Now is not { } was)
        {
            Version++;
            return;
        }

        var copies = was.Copies;
        Gpu.Defer(copies.Dispose);
        its.Now = null;
        Version++;
    }

    /// Each tile near enough and seen, with where its corner is from the camera.
    private IEnumerable<(Drawn Tile, float3 Offset)> Seen(Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        foreach (var (tile, its) in _tiles)
        {
            if (its.Now is not { } drawn)
                continue;
            var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
            var middle = offset + drawn.Middle;
            if (Length(middle) - drawn.Radius <= reach && sees(middle, drawn.Radius))
                yield return (drawn, offset);
        }
    }

    /// Of some bunches, those near enough and seen, in _seen; whether any is.
    private bool Look(ReadOnlySpan<Bunch> bunches, float3 offset, Func<float3, float, bool> sees)
    {
        _seen.Clear();
        foreach (var bunch in bunches)
        {
            var middle = offset + bunch.Middle;
            var near = Length(middle) - bunch.Radius;
            if (near <= reach && sees(middle, bunch.Radius))
                _seen.Add((bunch.First, bunch.Count, MathF.Max(near, NearestDetail)));
        }

        return _seen.Count > 0;
    }

    /// The bunches in _seen drawn of a mesh, each at the coarsest level whose error looks under a pixel; those next to one another at the same
    /// level at once.
    private void Draw(CommandBuffer cmd, Mesh mesh, Detail detail, BufferEx copies, float pixel)
    {
        var (first, count, drawing) = (0, 0, -1);
        foreach (var (from, of, near) in _seen)
        {
            var level = detail.Levels.Length - 1;
            while (level > 0 && detail.Errors[level] > pixel * near)
                level--;
            if (level == drawing && from == first + count)
            {
                count += of;
                continue;
            }

            Run();
            (first, count, drawing) = (from, of, level);
        }

        Run();

        void Run()
        {
            if (count > 0)
                mesh.DrawInstancesRange(cmd, copies, (long)first * Marshal.SizeOf<TieInstance>(), count, detail.Levels[drawing].First, detail.Levels[drawing].Count);
        }
    }

    /// Draws them in view within reach, with the painted objects' pipeline bound (the models' layout: set 0 each piece's maps; push each
    /// tile's offset).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, offset) in Seen(origin, cx, cy, cz, view.Sees))
        {
            push(offset);
            foreach (var (part, first, count) in tile.Parts)
            {
                if (!Look(tile.Bunches.AsSpan(first, count), offset, view.Sees))
                    continue;
                var model = part.Model!;
                for (var k = 0; k < model.Pieces.Length; k++)
                {
                    part.Maps[k].Bind(cmd, layout);
                    Draw(cmd, model.Mesh, model.Pieces[k], tile.Copies, parts.PixelAngle);
                }
            }
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade (with the copies' casters' pipeline bound; push each tile's
    /// offset): a model whole, however it's painted.
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, offset) in Seen(origin, cx, cy, cz, inCascade))
        {
            push(offset);
            for (var k = 0; k < tile.Parts.Length;)
            {
                var (part, first, count) = tile.Parts[k];
                for (k++; k < tile.Parts.Length && ReferenceEquals(tile.Parts[k].Part.Model, part.Model); k++)
                    count += tile.Parts[k].Count;
                if (part.Model is { Pieces.Length: > 0 } model && Look(tile.Bunches.AsSpan(first, count), offset, inCascade))
                    Draw(cmd, model.Mesh, model.Whole, tile.Copies, parts.PixelAngle * ShadowSlack);
            }
        }
    }

    public void Dispose()
    {
        foreach (var its in _tiles.Values)
            Free(its);
        _tiles.Clear();
    }
}
