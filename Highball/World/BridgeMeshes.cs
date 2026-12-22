using Brutal.VulkanApi;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's bridges (TrackNetwork.BridgesOf), drawn, as a concrete girder bridge is built; tracks side by side (TrackNetwork.Groups)
/// on one bridge: a deck slab across them all that their ballast lies on, a parapet along
/// its outer edges; two steel I-girders under each track; piers across the gap (as set by hand, else evenly), each a cap
/// beam across every track on round columns down into the ground (as many as its width needs), bearings on it under the girders; and at
/// each end an abutment, an end wall across the bridge with a wing wall each side running back into the embankment. Textured from the
/// Bridges textures (Concrete024B its deck, parapets and abutments; Concrete041C its piers; Rust010Dark, a dark rust brown, its girders and bearings); drawn
/// with the track's pipeline, a tile's bridges one mesh, and into the sun's shadows. A bridge set to be a truss is built as one instead
/// (BridgeMeshes.Truss), and one set to be a through plate girder as one (BridgeMeshes.PlateGirder).
public sealed partial class BridgeMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 3000f;

    /// Its parts' sizes (metres): the deck's reach past the outer tracks' middles and its depth, its parapets' height and thickness; the
    /// girders' offset from each track's middle, depth, web's and bottom flange's half widths and the flange's depth; the bearings'
    /// height; a pier's cap's reach past the outer girders, half length along and depth, its columns' radius, the most apart they stand
    /// and how deep they go into the ground; an abutment's reach past the outer tracks, its end wall's thickness, its wing walls' length
    /// and thickness; how far apart the deck's rows are.
    private const double DeckHalf = 2.6, DeckDepth = 0.45, ParapetHigh = 0.9, ParapetThick = 0.25, GirderOffset = 1.2, GirderDepth = 1.4,
        WebHalf = 0.12, FlangeHalf = 0.35, FlangeDepth = 0.2, BearingHigh = 0.15, CapPast = 1.0, CapAlong = 0.75, CapDepth = 1.0,
        ColumnRadius = 0.5, ColumnsApart = 5.0, Footing = 1.5, AbutmentHalf = 3.2, EndWall = 1.5, WingLength = 6.0, WingThick = 0.4,
        RowStep = 2.0;

    private readonly Dictionary<Tile, Mesh?> _tiles = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// A tile's bridges built again from those near it (groundAt: the ground under the trackbed, the route's metres), in place of what it
    /// had: each bridge of tracks side by side that's filed in it (its first track's middle in it).
    public void Set(Tile tile, List<TrackBridge> bridges, TrackNetwork network, Func<double, double, double> groundAt, List<RoadDeck>? roads = null)
    {
        if (_tiles.Remove(tile, out var was))
            was?.Dispose();
        if (Lay(tile, bridges, network, groundAt, roads).Build() is { } mesh)
            _tiles[tile] = mesh;
        Version++;
    }

    public void Remove(Tile tile)
    {
        if (_tiles.Remove(tile, out var was))
        {
            was?.Dispose();
            Version++;
        }
    }

    /// A tile's bridges laid out, ready to be built: each bridge of tracks side by side that's filed in it; and the tunnels' parts standing
    /// in it (BridgeMeshes.Tunnels).
    public static MeshBuilder Lay(Tile tile, List<TrackBridge> bridges, TrackNetwork network, Func<double, double, double> groundAt, List<RoadDeck>? roads = null)
    {
        var b = new MeshBuilder((tile.I * Tiles.Size, -tile.J * Tiles.Size));
        static float2 Of(string? set, string use) => new(MaterialLibrary.Code(8, MaterialLibrary.LookOf(set, use)), 0.5f);
        // (The tunnels and road bridges over gaps: the uses' own; road bridges set by hand: as set on them, else the uses'.)
        var (usesDeck, usesPier) = (Of(null, "Bridge.Deck"), Of(null, "Bridge.Piers"));
        foreach (var group in TrackNetwork.Groups(bridges, network))
        {
            // (What it's made of: as set on it, else the uses'.)
            var made = group.Materials;
            var (deck, pier, steel) = (Of(made.Deck, "Bridge.Deck"), Of(made.Piers, "Bridge.Piers"), Of(made.Steel, "Bridge.Steel"));
            var (bridge, from, to, offsets) = (group.Along, group.From, group.To, group.Offsets);
            if (bridge.Tile(network) != tile)
                continue;
            if (group.Type == BridgeType.ThroughTruss)
            {
                Truss(b, group, network, groundAt, deck, pier, steel);
                continue;
            }

            if (group.Type == BridgeType.PlateGirder)
            {
                PlateGirder(b, group, network, groundAt, deck, pier, steel);
                continue;
            }

            // (Laid out as its tracks lie at its middle; each place moved with them as they lie where it is: BridgeGroup.Lateral.)
            var lateral = group.Lateral(network);
            var (left, right) = (offsets.Max() + DeckHalf, offsets.Min() - DeckHalf);
            double3 Off(double s, double l, double y)
            {
                var (at, way, _) = bridge.Point(network, s);
                var side = JunctionGeometry.LeftOf(way);
                l = lateral(s, l);
                return new double3(at.X + side.X * l, y, at.Z + side.Z * l);
            }

            double Top(double s) => bridge.Point(network, s).Height;

            // (A strip along the bridge from one offset to another, at heights from its top; its normal the way of hint; textured along
            // it, and across or up it.)
            void Strip(double s0, double s1, double l0, double y0, double l1, double y1, double3 hint, float2 material)
            {
                var v0 = (float)(Math.Abs(l1 - l0) > Math.Abs(y1 - y0) ? l0 : y0);
                var v1 = (float)(Math.Abs(l1 - l0) > Math.Abs(y1 - y0) ? l1 : y1);
                b.Quad(Off(s0, l0, Top(s0) + y0), Off(s1, l0, Top(s1) + y0), Off(s1, l1, Top(s1) + y1), Off(s0, l1, Top(s0) + y1), hint,
                    new float2((float)s0, v0), new float2((float)s1, v0), new float2((float)s1, v1), new float2((float)s0, v1), material);
            }

            var length = to - from;
            var rows = Math.Max(1, (int)Math.Ceiling(length / RowStep));
            var (girderTop, girderBottom) = (-DeckDepth, -DeckDepth - GirderDepth);
            var down = new double3(0.0, -1.0, 0.0);
            for (var k = 0; k < rows; k++)
            {
                var (s0, s1) = (from + length * k / rows, from + length * (k + 1) / rows);
                var across = JunctionGeometry.LeftOf(bridge.Point(network, s0).Way);
                var outLeft = new double3(across.X, 0.0, across.Z);
                var outRight = new double3(-across.X, 0.0, -across.Z);
                // The deck: its top (under the ballast), its underside, its edges and their parapets (outside, inside, top).
                Strip(s0, s1, right, 0.0, left, 0.0, MeshBuilder.Up, deck);
                Strip(s0, s1, right, -DeckDepth, left, -DeckDepth, down, deck);
                foreach (var (edge, sign, outward, inward) in (ReadOnlySpan<(double, double, double3, double3)>)[(left, 1.0, outLeft, outRight), (right, -1.0, outRight, outLeft)])
                {
                    Strip(s0, s1, edge, -DeckDepth, edge, ParapetHigh, outward, deck);
                    Strip(s0, s1, edge - sign * ParapetThick, 0.0, edge - sign * ParapetThick, ParapetHigh, inward, deck);
                    Strip(s0, s1, edge, ParapetHigh, edge - sign * ParapetThick, ParapetHigh, MeshBuilder.Up, deck);
                }

                // Two girders under each track: each its web's faces, its bottom flange's sides, underside and top.
                foreach (var offset in offsets)
                    foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                    {
                        var g = offset + sign * GirderOffset;
                        Strip(s0, s1, g + WebHalf, girderTop, g + WebHalf, girderBottom + FlangeDepth, outLeft, steel);
                        Strip(s0, s1, g - WebHalf, girderTop, g - WebHalf, girderBottom + FlangeDepth, outRight, steel);
                        Strip(s0, s1, g + FlangeHalf, girderBottom, g + FlangeHalf, girderBottom + FlangeDepth, outLeft, steel);
                        Strip(s0, s1, g - FlangeHalf, girderBottom, g - FlangeHalf, girderBottom + FlangeDepth, outRight, steel);
                        Strip(s0, s1, g - FlangeHalf, girderBottom, g + FlangeHalf, girderBottom, down, steel);
                        Strip(s0, s1, g - FlangeHalf, girderBottom + FlangeDepth, g + FlangeHalf, girderBottom + FlangeDepth, MeshBuilder.Up, steel);
                    }
            }

            // The piers (the group's: set by hand, else evenly): a cap beam across every track, on columns as many as its width needs,
            // bearings under the girders.
            var (capLeft, capRight) = (offsets.Max() + GirderOffset + CapPast, offsets.Min() - GirderOffset - CapPast);
            void Pier(double s)
            {
                var (at, way, height) = bridge.Point(network, s);
                var side = JunctionGeometry.LeftOf(way);
                (double X, double Z) Across(double w) => (at.X + side.X * w, at.Z + side.Z * w);
                (double X, double Z) Beside(double l) => Across(lateral(s, l));
                var capTop = height + girderBottom - BearingHigh;
                if (groundAt(at.X, at.Z) > capTop)
                    return;
                var (cl, cr) = (lateral(s, capLeft), lateral(s, capRight));
                b.Box(Across((cl + cr) * 0.5), way, CapAlong, (cl - cr) * 0.5, capTop - CapDepth, capTop, pier);
                foreach (var offset in offsets)
                    foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                        b.Box(Beside(offset + sign * GirderOffset), way, 0.3, 0.3, capTop, capTop + BearingHigh, steel);
                var (inner0, inner1) = (capRight + CapPast, capLeft - CapPast);
                var columns = Math.Max(2, (int)Math.Ceiling((inner1 - inner0) / ColumnsApart) + 1);
                for (var c = 0; c < columns; c++)
                {
                    var foot = Beside(inner0 + (inner1 - inner0) * c / (columns - 1));
                    var ground = groundAt(foot.X, foot.Z);
                    if (ground < capTop - CapDepth)
                        b.Column(foot, ColumnRadius, ground - Footing, capTop - CapDepth, pier);
                }
            }

            foreach (var share in group.Piers)
                Pier(from + length * share);

            // The abutments, just past each end (none where the track runs on over the gap, past a node, on another bridge: a pier there): an end wall across the bridge, a wing wall each side back into the embankment.
            var (wallLeft, wallRight) = (offsets.Max() + AbutmentHalf, offsets.Min() - AbutmentHalf);
            foreach (var (s, out_) in (ReadOnlySpan<(double, double)>)[(from, -1.0), (to, 1.0)])
            {
                if (network.RunsOn(bridge with { From = from, To = to }, out_ > 0.0) is (true, var pierHere))
                {
                    if (pierHere && !group.Clear.Any(c => s > c.From && s < c.To))
                        Pier(s);
                    continue;
                }

                var (at, way, height) = bridge.Point(network, s);
                var outward = (X: way.X * out_, Z: way.Z * out_);
                var side = JunctionGeometry.LeftOf(way);
                (double X, double Z) Place(double ahead, double w) => (at.X + outward.X * ahead + side.X * w, at.Z + outward.Z * ahead + side.Z * w);
                var foot = Math.Min(groundAt(at.X, at.Z), height + girderBottom) - Footing;
                var (wl, wr) = (lateral(s, wallLeft), lateral(s, wallRight));
                b.Box(Place(EndWall * 0.5, (wl + wr) * 0.5), way, EndWall * 0.5, (wl - wr) * 0.5, foot, height, deck);
                foreach (var (l, thick) in (ReadOnlySpan<(double, double)>)[(wallLeft, -WingThick * 0.5), (wallRight, WingThick * 0.5)])
                {
                    var (middle, along) = WingOn(Off(s, l, 0.0), Off(s - out_, l, 0.0), side, thick);
                    b.Box(middle, along, WingLength * 0.5, WingThick * 0.5, foot, height + ParapetHigh * 0.5, deck);
                }
            }
        }

        // (The bridge spans filed in it, each built to fit the tracks on it.)
        foreach (var span in SpansIn(tile, network))
            Span(b, span, bridges.FindAll(x => x.Span is { } on && on.Id == span.Id && on.Tile == span.Tile), network, groundAt, Of(span.DeckMaterial, "Bridge.Deck"),
                Of(span.PierMaterial, "Bridge.Piers"), Of(span.SteelMaterial, "Bridge.Steel"));

        Tunnels(b, tile, network, usesDeck, usesPier);
        foreach (var road in roads ?? [])
            RoadDeck(b, road, groundAt, Of(road.Object?.DeckMaterial, "Bridge.Deck"), Of(road.Object?.PierMaterial, "Bridge.Piers"));
        return b;
    }

    /// A wing wall's middle and way: on out from an abutment's end along the line its bridge's side comes in on (as that runs over its last
    /// metre, edge from inside), so it carries the side wall on and doesn't cut across a track that draws away from the bridge's own;
    /// moved across (left of the bridge's way, side) so far, to stand inside its edge.
    private static ((double X, double Z) Middle, (double X, double Z) Way) WingOn(double3 edge, double3 inside, (double X, double Z) side, double across)
    {
        var (dx, dz) = (edge.X - inside.X, edge.Z - inside.Z);
        var l = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
        var way = (X: dx / l, Z: dz / l);
        var ahead = EndWall + WingLength * 0.5;
        return ((edge.X + way.X * ahead + side.X * across, edge.Z + way.Z * ahead + side.Z * across), way);
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw.
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f + 120f));
    }

    /// Draws them in view within DrawReach, with the track's pipeline and textures bound (push each tile's offset).
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, mesh) in _tiles)
        {
            if (mesh is null || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            mesh.Draw(cmd);
        }
    }

    /// Draws them into the sun's shadows, those that could shade the cascade (push each tile's offset).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, mesh) in _tiles)
        {
            if (mesh is null || Where(tile, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var mesh in _tiles.Values)
            mesh?.Dispose();
        _tiles.Clear();
    }
}
