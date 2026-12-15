using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Bridges page, for the roads' bridges (RoadBridges): a line along each one's deck and a ring at each of
/// its ends and piers, as the track's bridges have (EditorScreen.BridgeEdit). A press on its line picks it; on a ring, picks that part and
/// drags it: an end along its road (no nearer the other than BridgeShortest), a pier between its neighbours (no nearer than PierRoom);
/// let go, the bridge's set so, its road graded to it again, as one change to undo. Picked, the window's Road bridge section adds a pier
/// (in the middle of its longest span), takes the picked one away, or sets its piers evenly again (Delete does the last two).
public sealed partial class EditorScreen
{
    /// The road bridge picked (its id and tile) and its part (an end, or a pier by number: BridgePart); the part being dragged and where
    /// it's got to (the route's metres: on its road for an end, on its line for a pier).
    private (int Id, Tile Tile, BridgePart Part)? _roadBridgePicked;
    private (double X, double Z)? _roadBridgeDragTo;

    /// The road bridges filed in the tiles of the track on screen.
    private List<RouteObject> RoadBridgesInView()
    {
        var found = new List<RouteObject>();
        foreach (var tile in _visibleSegments.Select(s => s.Tile).Distinct())
            if (_world.Track.TileObjects.TryGetValue(tile, out var objects))
                found.AddRange(objects.Values.Where(RoadBridges.IsRoadBridge));
        return found;
    }

    /// The road bridge picked, as it is now.
    private RouteObject? RoadBridgePicked() =>
        _roadBridgePicked is { } p && _world.Track.TileObjects.TryGetValue(p.Tile, out var objects) && objects.TryGetValue(p.Id, out var bridge) &&
        RoadBridges.IsRoadBridge(bridge)
            ? bridge
            : null;

    /// A road bridge's length (metres), and its piers (shares of the way from its first end, as they're built: RoadBridges.PiersOf).
    private static double RoadBridgeLength(RouteObject bridge) =>
        Math.Sqrt((bridge.EndX - bridge.X) * (bridge.EndX - bridge.X) + (bridge.EndZ - bridge.Z) * (bridge.EndZ - bridge.Z));

    private double[] RoadBridgePiers(RouteObject bridge) => [.. _world.RoadBridges.PiersOf(bridge)];

    /// Where so far along a road bridge's line (a share of the way) is, on its deck, in the world.
    private static (double X, double Y, double Z) RoadBridgeAt(TerrainSource source, RouteObject bridge, double share)
    {
        var (x, z) = source.FromRoute((bridge.X + (bridge.EndX - bridge.X) * share, bridge.Z + (bridge.EndZ - bridge.Z) * share));
        return (x, bridge.Y, z);
    }

    /// Where along a road bridge's line a part of it is (a share of the way).
    private static double ShareOf(BridgePart part, double[] piers) => part.End ? (part.Far ? 1.0 : 0.0) : piers[part.Pier];

    /// Once a frame on the Bridges page, before the track's bridges: a picked part of a road bridge dragged, set once let go; Delete with
    /// one picked takes its pier away or sets its piers evenly again; a press on a road bridge's ring picks that part and starts dragging
    /// it, on its line picks it. Whether it took the input.
    private bool RoadBridgeEditInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var picked = RoadBridgePicked();
        if (picked is null)
            (_roadBridgePicked, _roadBridgeDragTo) = (null, null);

        if (_roadBridgeDragTo is not null && picked is { } dragged && _roadBridgePicked is { } held)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                    _roadBridgeDragTo = RoadBridgeDragged(dragged, held.Part, source.ToRoute(ground.X, ground.Z));
                return true;
            }

            var to = _roadBridgeDragTo.Value;
            _roadBridgeDragTo = null;
            var piers = RoadBridgePiers(dragged);
            if (held.Part.End)
            {
                var (first, last) = held.Part.Far ? ((dragged.X, dragged.Z), to) : (to, (dragged.EndX, dragged.EndZ));
                // (Its piers kept where they stand, those still on it.)
                var kept = piers.Select(p => (dragged.X + (dragged.EndX - dragged.X) * p, dragged.Z + (dragged.EndZ - dragged.Z) * p))
                    .Select(p => Along(first, last, p)).Where(s => s > 0.0 && s < 1.0).Order().ToArray();
                SetRoadBridge(source, dragged, first, last, dragged.Piers is null ? null : kept);
            }
            else
            {
                piers[held.Part.Pier] = Along((dragged.X, dragged.Z), (dragged.EndX, dragged.EndZ), to);
                SetRoadBridge(source, dragged, (dragged.X, dragged.Z), (dragged.EndX, dragged.EndZ), [.. piers.Order()]);
            }

            return true;
        }

        if (picked is not null && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_roadBridgePicked is { Part.End: false } pier)
                DeleteRoadPier(source, picked, pier.Part.Pier);
            else
                SetRoadBridge(source, picked, (picked.X, picked.Z), (picked.EndX, picked.EndZ), null);
            Sfx.Back();
            return true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        // (A ring first, nearest; else a bridge's line.)
        (RouteObject Bridge, BridgePart Part)? hit = null;
        var nearest = S(SpotPixels);
        var bridges = RoadBridgesInView();
        foreach (var bridge in bridges)
            foreach (var (part, share) in RoadBridgeParts(RoadBridgePiers(bridge)))
                if (Project(RoadBridgeAt(source, bridge, share), origin, size) is { } at && Distance(at, io.MousePos) < nearest)
                    (hit, nearest) = ((bridge, part), Distance(at, io.MousePos));
        if (hit is { } ring)
        {
            ClearSelection();
            (_bridgePicked, _bridgeDragAt) = (null, null);
            _roadBridgePicked = (ring.Bridge.Id, ring.Bridge.Tile, ring.Part);
            // (Picked; dragged only with Move.)
            _roadBridgeDragTo = !PartsMove ? null : ring.Part.End
                ? ring.Part.Far ? (ring.Bridge.EndX, ring.Bridge.EndZ) : (ring.Bridge.X, ring.Bridge.Z)
                : Point(ring.Bridge, RoadBridgePiers(ring.Bridge)[ring.Part.Pier]);
            return true;
        }

        foreach (var bridge in bridges)
            if (Project(RoadBridgeAt(source, bridge, 0.0), origin, size) is { } a && Project(RoadBridgeAt(source, bridge, 1.0), origin, size) is { } b &&
                DistanceToLine(io.MousePos, a, b) < S(SpotPixels))
            {
                ClearSelection();
                (_bridgePicked, _bridgeDragAt) = (null, null);
                _roadBridgePicked = (bridge.Id, bridge.Tile, BridgePart.First);
                return true;
            }

        _roadBridgePicked = null;
        return false;
    }

    /// A road bridge's parts and where along it each is: its ends, and its piers.
    private static IEnumerable<(BridgePart Part, double Share)> RoadBridgeParts(double[] piers)
    {
        yield return (BridgePart.First, 0.0);
        yield return (BridgePart.Last, 1.0);
        for (var k = 0; k < piers.Length; k++)
            yield return (BridgePart.PierOf(k), piers[k]);
    }

    /// So far along a road bridge's line (a share of the way), in the route's metres.
    private static (double X, double Z) Point(RouteObject bridge, double share) =>
        (bridge.X + (bridge.EndX - bridge.X) * share, bridge.Z + (bridge.EndZ - bridge.Z) * share);

    /// How far along the line from one place to another a place is (a share of the way).
    private static double Along((double X, double Z) from, (double X, double Z) to, (double X, double Z) p)
    {
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        return ((p.X - from.X) * dx + (p.Z - from.Z) * dz) / Math.Max(dx * dx + dz * dz, 1e-9);
    }

    /// Where a part of a road bridge can be dragged to: an end onto its road (the nearest place on it), no nearer the other end than
    /// BridgeShortest; a pier along its line, no nearer its neighbours (or an end) than PierRoom.
    private (double X, double Z) RoadBridgeDragged(RouteObject bridge, BridgePart part, (double X, double Z) p)
    {
        if (part.End)
        {
            (double X, double Z) other = part.Far ? (bridge.X, bridge.Z) : (bridge.EndX, bridge.EndZ);
            var was = part.Far ? (bridge.EndX, bridge.EndZ) : (bridge.X, bridge.Z);
            if (_world.RoadBridges.RoadOf(bridge).MinBy(s => s.Part.DistanceTo(p)) is not { } road)
                return was;
            var on = road.Part.At(road.Part.NearestShare(p));
            var apart = Math.Sqrt((on.X - other.X) * (on.X - other.X) + (on.Z - other.Z) * (on.Z - other.Z));
            return apart >= BridgeShortest ? on : was;
        }

        var piers = RoadBridgePiers(bridge);
        var length = Math.Max(RoadBridgeLength(bridge), 1e-9);
        var room = PierRoom / length;
        var low = (part.Pier > 0 ? piers[part.Pier - 1] : 0.0) + room;
        var high = (part.Pier < piers.Length - 1 ? piers[part.Pier + 1] : 1.0) - room;
        var share = Along((bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ), p);
        return Point(bridge, low < high ? Math.Clamp(share, low, high) : piers[part.Pier]);
    }

    /// A road bridge set again, as one change to undo: its ends (on its road), its piers (null: set evenly), and what it's made of (none
    /// given: as it is; a material null: its use's own); its road (as it was
    /// and as it is) graded to it again.
    private void SetRoadBridge(TerrainSource source, RouteObject bridge, (double X, double Z) from, (double X, double Z) to, double[]? piers,
        (string? Deck, string? Piers)? materials = null)
    {
        BeginChange();
        var graded = _world.RoadBridges.RoadOf(bridge);
        var made = materials ?? (bridge.DeckMaterial, bridge.PierMaterial);
        var set = bridge with { X = from.X, Z = from.Z, EndX = to.X, EndZ = to.Z, Piers = piers, Tile = Tiles.Under(from), DeckMaterial = made.Deck,
            PierMaterial = made.Piers };
        _world.Track.Replace(bridge, set);
        // (What it's made of alone changed: only its meshes built again, its road and the ground as they are.)
        if (materials is not null)
        {
            EndChange();
            _world.BridgesDue([set.Tile]);
            if (_roadBridgePicked is { } part)
                _roadBridgePicked = (set.Id, set.Tile, part.Part);
            return;
        }

        graded.UnionWith(_world.RoadBridges.RoadOf(set));
        _world.Roads.Regrade(graded, source.LoadedGroundAtRoute(), _world.CrossingHeightAt(source), _world.RoadBridges.RoadLeast());
        EndChange();
        _world.TrackbedDue(graded.Select(s => s.Tile).Append(bridge.Tile).Append(set.Tile).Distinct());
        if (_roadBridgePicked is { } held)
            _roadBridgePicked = (set.Id, set.Tile, held.Part);
    }

    /// A pier added in the middle of a road bridge's longest span.
    private void AddRoadPier(TerrainSource source, RouteObject bridge)
    {
        var piers = RoadBridgePiers(bridge);
        double[] marks = [0.0, .. piers, 1.0];
        var widest = Enumerable.Range(0, marks.Length - 1).MaxBy(k => marks[k + 1] - marks[k]);
        SetRoadBridge(source, bridge, (bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ), [.. piers.Append((marks[widest] + marks[widest + 1]) * 0.5).Order()]);
    }

    /// A road bridge's pier taken away.
    private void DeleteRoadPier(TerrainSource source, RouteObject bridge, int pier)
    {
        var piers = RoadBridgePiers(bridge);
        SetRoadBridge(source, bridge, (bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ), [.. piers.Where((_, k) => k != pier)]);
        if (_roadBridgePicked is { } held)
            _roadBridgePicked = held with { Part = BridgePart.First };
    }

    /// The Bridges page's Road bridge section, with one picked: what its deck and piers are made of, its length and spans; add a pier, take the picked one away, or set its
    /// piers evenly again.
    private void RoadBridgeSection(TerrainSource source, float width)
    {
        if (_roadBridgePicked is not { } held || RoadBridgePicked() is not { } bridge)
            return;
        Section("Road bridge");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        var ends = ((bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ));
        if (MaterialRow("Deck", "roadbridgedeck", bridge.DeckMaterial, "Bridge.Deck", ["Concrete", "Masonry"], false, width, out var deck))
            SetRoadBridge(source, bridge, ends.Item1, ends.Item2, bridge.Piers, (deck, bridge.PierMaterial));
        if (MaterialRow("Piers", "roadbridgepiers", bridge.PierMaterial, "Bridge.Piers", ["Concrete", "Masonry"], false, width, out var piers))
            SetRoadBridge(source, bridge, ends.Item1, ends.Item2, bridge.Piers, (bridge.DeckMaterial, piers));

        var spans = RoadBridgePiers(bridge).Length + 1;
        ImGui.TextWrapped($"{Distance(RoadBridgeLength(bridge))} · {spans} {(spans == 1 ? "span" : "spans")}");
        if (Segment("Add pier##roadbridge", false, half, Accent))
            AddRoadPier(source, bridge);
        ImGui.SameLine();
        ImGui.BeginDisabled(held.Part.End);
        if (Segment("Delete pier##roadbridge", false, half, Accent))
            DeleteRoadPier(source, bridge, held.Part.Pier);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(bridge.Piers is null);
        if (Segment("Reset to automatic##roadbridge", false, new float2(width, 0f), Accent))
            SetRoadBridge(source, bridge, (bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ), null);
        ImGui.EndDisabled();
    }

    /// The road bridges on the Bridges page: a line along each one's deck (the picked one's white) and its rings; a part being dragged,
    /// where it's got to.
    private void DrawRoadBridges(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var picked = RoadBridgePicked();
        foreach (var bridge in RoadBridgesInView())
        {
            var mine = picked?.Id == bridge.Id;
            var (from, to) = ((bridge.X, bridge.Z), (bridge.EndX, bridge.EndZ));
            if (mine && _roadBridgeDragTo is { } end && _roadBridgePicked is { Part.End: true } dragging)
                (from, to) = dragging.Part.Far ? (from, end) : (end, to);
            var line = bridge with { X = from.Item1, Z = from.Item2, EndX = to.Item1, EndZ = to.Item2 };
            if (Project(RoadBridgeAt(source, line, 0.0), origin, size) is { } a && Project(RoadBridgeAt(source, line, 1.0), origin, size) is { } b)
                draw.AddLine(a, b, mine ? Rgba.White.WithAlpha(0.9f) : Accent.WithAlpha(0.6f), S(mine ? 3f : 2f));
            foreach (var (part, share) in RoadBridgeParts(RoadBridgePiers(bridge)))
            {
                var held = mine && _roadBridgePicked is { } p && p.Part == part;
                if (held && _roadBridgeDragTo is not null)
                    continue;
                if (Project(RoadBridgeAt(source, bridge, share), origin, size) is { } at)
                    RingDot(draw, at, held, part.End);
            }

            if (mine && _roadBridgeDragTo is { } now && _roadBridgePicked is { } dragged)
            {
                var (x, z) = source.FromRoute(now);
                if (Project((x, bridge.Y, z), origin, size) is { } at)
                    RingDot(draw, at, true, dragged.Part.End);
            }
        }
    }
}
