using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's roads (RoadNetwork), drawn: each piece as its preset has it (RoadSection) along its part, over the Road textures (its
/// surface's variant) with the track's pipeline, as a crossing's road is: one carriageway crowned in its middle, or a divided road's two,
/// each falling to its outer edge (Crossings.Crossfall), the median left to the ground between; its edges skirted down to the ground; and painted
/// (the MUTCD's lines): white edge lines (yellow inside a divided road's), white dashes between lanes, a dashed or double yellow down the
/// middle. Its height along it its own (RoadSegment.Heights, as laid); the ground shaped under it with the trackbed (BedOf). Each end
/// cut along the line it meets what's there on (Joint): a crossing's road's end line where it's on one, the line halfway between the two
/// pieces' ways where two meet, else square; so edges and paint meet with no gap or overlap; and an end on a crossing's road's end at
/// that road's height there (Met), whatever its node's. A tile's pieces one mesh, built again when they change.
public sealed class RoadMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// How far apart a piece's rows are along it (metres). How much a carriageway falls a metre out from its crown, how far its edges'
    /// skirts fall, the pavement's depth over the ground shaped under it and how far past its edges that's flat are a crossing's road's
    /// (Crossings.Crossfall, CrossingMeshes.Skirt, Crossings.Pavement, Crossings.Shoulder), so the two meet; its paint's as RoadSection
    /// measures it.
    private const double RowStep = 2.0;

    private readonly Dictionary<Tile, (Mesh? Mesh, int Signature)> _tiles = [];

    /// A crossing's road's end a road's node is on: the way across it (the crossing's left), and the crossing's road's height there at its
    /// middle.
    public readonly record struct CrossingEnd((double X, double Z) Across, double Height);

    /// A piece's heights (RoadNetwork.HeightsFor), an end on a crossing's road's end brought to that road's height there, the difference
    /// spread evenly along the piece (so the crossing's what it meets, whatever height its node was laid at).
    private static double[] Met(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var heights = RoadNetwork.HeightsFor(segment);
        var (first, last) = RoadNetwork.EndsOf(segment);
        var (d0, d1) = (crossingEnd(first) is { } a ? a.Height - heights[0] : 0.0, crossingEnd(last) is { } b ? b.Height - heights[^1] : 0.0);
        if (d0 == 0.0 && d1 == 0.0)
            return heights;
        var n = heights.Length - 1;
        return [.. heights.Select((h, k) => h + d0 + (d1 - d0) * k / Math.Max(n, 1))];
    }


    private static double HeightAt(double[] heights, double t)
    {
        var x = Math.Clamp(t, 0.0, 1.0) * (heights.Length - 1);
        var k = Math.Min((int)x, heights.Length - 2);
        return heights[k] + (heights[k + 1] - heights[k]) * (x - k);
    }

    /// How far a carriageway's surface is under its crown, so far from the road's middle.
    private static double Fall(RoadSection section, double left) =>
        Crossings.Crossfall * (section.Divided ? Math.Max(Math.Abs(left) - section.Inner, 0.0) : Math.Abs(left));

    /// A piece as the trackbed shapes the ground under it: its middle, the ground Crossings.Pavement under its edges' surface, flat as
    /// far as Crossings.Shoulder past its outer edges (as a crossing's road's is).
    public static Trackbed.Road BedOf(RoadSegment segment, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var section = RoadSection.Of(segment.Type);
        var heights = Met(segment, crossingEnd);
        var edge = Fall(section, section.Outer) + Crossings.Pavement;
        return new Trackbed.Road(segment.Part, [.. heights.Select(h => (float)(h - edge))], section.Outer + Crossings.Shoulder);
    }

    /// The roads to draw: each tile of the pieces given whose pieces (their ids, types, surfaces, nodes' heights, and how their ends are
    /// cut) have changed built again, and those with none let go. crossingEnd: the crossing's road's end a node's on, or null where there's
    /// none.
    public void Set(IReadOnlyDictionary<Tile, HashSet<RoadSegment>> byTile, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        foreach (var tile in _tiles.Keys.Where(t => !byTile.TryGetValue(t, out var set) || set.Count == 0).ToList())
        {
            _tiles[tile].Mesh?.Dispose();
            _tiles.Remove(tile);
        }

        foreach (var (tile, segments) in byTile)
        {
            if (segments.Count == 0)
                continue;
            var signature = segments.Aggregate(segments.Count, (h, s) => HashCode.Combine(HashCode.Combine(h, s.Id, s.Type, s.Surface, s.Centre, s.From.Y, s.To.Y, s.Heights),
                Joint(s, s.From, crossingEnd), Joint(s, s.To, crossingEnd), crossingEnd(s.From)?.Height, crossingEnd(s.To)?.Height));
            if (_tiles.TryGetValue(tile, out var was) && was.Signature == signature)
                continue;
            was.Mesh?.Dispose();
            _tiles[tile] = (Build(tile, segments, crossingEnd), signature);
        }
    }

    /// The way across a piece's end at one of its nodes, as it's cut (its left, as the piece's part runs, to go so far out from its
    /// middle): along a crossing's road's end line where the node's on one; along the line halfway between the two pieces' ways where two
    /// meet there, stretched so its edges stay its width from its middle; null (square) where it meets nothing.
    private static (double X, double Z)? Joint(RoadSegment segment, RoadNode node, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var own = AcrossAt(segment, node);
        if (crossingEnd(node) is { Across: var end })
            return end.X * own.X + end.Z * own.Z < 0.0 ? (-end.X, -end.Z) : end;
        if (node.Segments.Count != 2)
            return null;
        var other = AcrossAt(node.Segments[0] == segment ? node.Segments[1] : node.Segments[0], node);
        if (other.X * own.X + other.Z * own.Z < 0.0)
            other = (-other.X, -other.Z);
        var (mx, mz) = (own.X + other.X, own.Z + other.Z);
        var length = Math.Sqrt(mx * mx + mz * mz);
        if (length < 1e-9)
            return null;
        (mx, mz) = (mx / length, mz / length);
        var stretch = 1.0 / Math.Max(mx * own.X + mz * own.Z, 0.5);
        return (mx * stretch, mz * stretch);
    }

    /// A piece's way across (its left, as its part runs) at one of its nodes.
    private static (double X, double Z) AcrossAt(RoadSegment segment, RoadNode node) =>
        JunctionGeometry.LeftOf(segment.Part.DirectionAt(RoadNetwork.EndsOf(segment).First == node ? 0.0 : 1.0));

    /// A tile's pieces built (metres from its corner).
    private static Mesh? Build(Tile tile, IEnumerable<RoadSegment> segments, Func<RoadNode, CrossingEnd?> crossingEnd)
    {
        var b = new MeshBuilder((tile.I * Tiles.Size, -tile.J * Tiles.Size));
        foreach (var segment in segments)
        {
            var section = RoadSection.Of(segment.Type);
            var heights = Met(segment, crossingEnd);
            var part = segment.Part;
            var length = part.Length;
            var rows = Math.Max(1, (int)Math.Ceiling(length / RowStep));
            var material = new float2(6f, TrackTextures.SeedOf("Road", Crossings.RoadVariant(segment.Surface)));
            // (Its ends cut as they meet what's there: its part's From's node, and its To's.)
            var (first, last) = RoadNetwork.EndsOf(segment);
            var (startCut, endCut) = (Joint(segment, first, crossingEnd), Joint(segment, last, crossingEnd));
            var row = length / rows;

            double3 At(double s, double left, double down = 0.0)
            {
                var t = s / length;
                var (x, z) = part.At(t);
                var side = JunctionGeometry.LeftOf(part.DirectionAt(t));
                // (Over its first and last rows, turned from its own way across to the line its end's cut along.)
                if (startCut is { } a && s < row)
                    side = (a.X + (side.X - a.X) * (s / row), a.Z + (side.Z - a.Z) * (s / row));
                else if (endCut is { } e && s > length - row)
                    side = (e.X + (side.X - e.X) * ((length - s) / row), e.Z + (side.Z - e.Z) * ((length - s) / row));
                var paved = Math.Clamp(Math.Abs(left), section.Inner, section.Outer) * Math.Sign(left);
                return new double3(x + side.X * left, HeightAt(heights, t) - Fall(section, paved) - down, z + side.Z * left);
            }

            // (Across each carriageway: its edges, and a crown or its lanes between.)
            var carriageways = section.Divided
                ? new[] { new[] { section.Outer, (section.Outer + section.Inner) * 0.5, section.Inner }, new[] { -section.Inner, -(section.Outer + section.Inner) * 0.5, -section.Outer } }
                : new[] { new[] { section.Outer, section.Outer * 0.5, 0.0, -section.Outer * 0.5, -section.Outer } };
            for (var k = 0; k < rows; k++)
            {
                var (s0, s1) = (length * k / rows, length * (k + 1) / rows);
                foreach (var across in carriageways)
                {
                    for (var c = 0; c + 1 < across.Length; c++)
                        b.Quad(At(s0, across[c]), At(s1, across[c]), At(s1, across[c + 1]), At(s0, across[c + 1]), MeshBuilder.Up,
                            new float2((float)s0, (float)across[c]), new float2((float)s1, (float)across[c]), new float2((float)s1, (float)across[c + 1]),
                            new float2((float)s0, (float)across[c + 1]), material);

                    // (Its edges' skirts, sloping out and down.)
                    foreach (var edge in (ReadOnlySpan<double>)[across[0], across[^1]])
                    {
                        var out_ = edge + Math.Sign(edge) * CrossingMeshes.Skirt * 1.5;
                        b.Quad(At(s0, edge), At(s1, edge), At(s1, out_, CrossingMeshes.Skirt), At(s0, out_, CrossingMeshes.Skirt), MeshBuilder.Up,
                            new float2((float)s0, (float)edge), new float2((float)s1, (float)edge), new float2((float)s1, (float)out_), new float2((float)s0, (float)out_),
                            material);
                    }
                }
            }

            // (A line of paint so far from the middle, yellow or white, solid or dashed: each line its own worn stripe of the paint's
            // texture, along it in metres and across it from its left edge to its right.)
            var lines = 0;
            void Line(double left, bool yellow, bool dashed)
            {
                var paint = RoadSection.LineMaterial(yellow, segment.Id * 7 + lines++);
                for (var k = 0; k < rows; k++)
                {
                    var (s0, s1) = (length * k / rows, length * (k + 1) / rows);
                    if (dashed)
                    {
                        var period = RoadSection.Dash + RoadSection.Gap;
                        var start = Math.Floor(s0 / period) * period;
                        (s0, s1) = (Math.Max(s0, start), Math.Min(s1, start + RoadSection.Dash));
                        if (s1 <= s0)
                            continue;
                    }

                    var w = RoadSection.LineWidth * 0.5;
                    b.Quad(At(s0, left + w, -RoadSection.PaintLift), At(s1, left + w, -RoadSection.PaintLift), At(s1, left - w, -RoadSection.PaintLift), At(s0, left - w, -RoadSection.PaintLift), MeshBuilder.Up,
                        new float2((float)s0, 0f), new float2((float)s1, 0f), new float2((float)s1, 1f), new float2((float)s0, 1f), paint);
                }
            }

            // (A dirt road's not painted, as a crossing's isn't.)
            if (segment.Surface == "Dirt")
                continue;
            var laneFrom = section.Inner + section.InnerShoulder;
            foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
            {
                if (section.EdgeLines)
                {
                    Line(sign * (laneFrom + section.LanesEach * section.Lane), false, false);
                    if (section.Divided)
                        Line(sign * laneFrom, true, false);
                }

                for (var lane = 1; lane < section.LanesEach; lane++)
                    Line(sign * (laneFrom + lane * section.Lane), false, true);
            }

            if (!section.Divided)
                foreach (var (left, dashed) in RoadSection.CentreLines(segment.Centre))
                    Line(left, true, dashed);
        }

        return b.Build();
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f + 60f));
    }

    /// Draws them in view within DrawReach, with the track's pipeline and textures bound (push each tile's offset).
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (mesh, _)) in _tiles)
        {
            if (mesh is null || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var (mesh, _) in _tiles.Values)
            mesh?.Dispose();
        _tiles.Clear();
    }
}
