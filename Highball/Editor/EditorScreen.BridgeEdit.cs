using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Bridges page (TrackNetwork.BridgesOf, Groups): a ring at the middle of each bridge's abutments (its ends)
/// and of each pier, on its deck. A click on one picks it; with Move, a press drags it along the track: an end forward or back (no nearer the other than
/// BridgeShortest), a pier between its neighbours; let go, the bridge is set so by hand (a Bridge object for each of its tracks, its ends,
/// piers and what it's built as), as one change to undo. Picked, the window's Bridge section sets what it's built as (a girder bridge or
/// a truss), adds a pier (in the middle of its longest span), takes the picked one away, or lets the bridge go back to being found and its
/// piers set evenly (Delete does the last two).
public sealed partial class EditorScreen
{
    /// A part of a bridge: its first end, its far end, or a pier (by number).
    private readonly record struct BridgePart(bool End, bool Far, int Pier)
    {
        public static BridgePart First => new(true, false, -1);
        public static BridgePart Last => new(true, true, -1);
        public static BridgePart PierOf(int k) => new(false, false, k);
    }

    /// The bridge picked (its Along bridge's run's first segment, and a place along that run within it: the picked part's), and its part;
    /// the part being dragged, and how far along Along's run it's got.
    private (TrackSegment Run, double At, BridgePart Part)? _bridgePicked;
    private double? _bridgeDragAt;

    /// The bridge picked, among those on screen.
    private BridgeGroup? Picked(List<BridgeGroup> groups) => _bridgePicked is { } p
        ? groups.Find(g => g.Along.Run[0].Segment == p.Run && p.At >= g.From - 1.0 && p.At <= g.To + 1.0)
        : null;

    /// How near each other a bridge's ends can be brought, and a pier to an end or another pier (metres).
    private const double BridgeShortest = TrackNetwork.BridgeLeast, PierRoom = 4.0;

    /// The bridges of the track on screen, gathered into those carrying tracks side by side.
    private List<BridgeGroup> BridgesInView(TerrainSource source)
    {
        var groundAt = source.LoadedGroundAtRoute();
        var bridges = new List<TrackBridge>();
        foreach (var segment in _visibleSegments)
            TrackNetwork.AddBridges(bridges, _world.Track.BridgesOn(segment, groundAt));
        return TrackNetwork.Groups(bridges, _world.Track);
    }

    /// Where along Along's run a part of a bridge is.
    private static double AlongOf(BridgeGroup group, BridgePart part) =>
        part.End ? (part.Far ? group.To : group.From) : group.From + (group.To - group.From) * group.Piers[part.Pier];

    /// Where a part of a bridge's ring is: on its deck, between its outer tracks, so far along Along's run.
    private (double X, double Y, double Z) RingOf(TerrainSource source, BridgeGroup group, double s)
    {
        var (at, way, height) = group.Along.Point(_world.Track, s);
        var left = JunctionGeometry.LeftOf(way);
        var ground = Ground(source, (at.X + left.X * group.Middle, at.Z + left.Z * group.Middle));
        return (ground.X, height, ground.Z);
    }

    /// Each part of the bridges on screen, with its group and where its ring is on screen.
    private IEnumerable<(BridgeGroup Group, BridgePart Part, float2 At)> BridgeRings(TerrainSource source, List<BridgeGroup> groups, float2 origin, float2 size)
    {
        foreach (var group in groups)
        {
            var parts = new List<BridgePart> { BridgePart.First, BridgePart.Last };
            parts.AddRange(Enumerable.Range(0, group.Piers.Length).Select(BridgePart.PierOf));
            foreach (var part in parts)
                if (Project(RingOf(source, group, AlongOf(group, part)), origin, size) is { } at)
                    yield return (group, part, at);
        }
    }

    /// Once a frame on the Edit page, before the track's own: a picked part dragged along, set once let go; Delete with one picked takes
    /// a pier away or lets the bridge be found again; a click on a ring picks it (with Move, starts dragging it). Whether it took the input.
    private bool BridgeEditInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var groups = BridgesInView(source);
        var picked = Picked(groups);
        if (picked is null)
            (_bridgePicked, _bridgeDragAt) = (null, null);

        if (_bridgeDragAt is not null && picked is { } dragged && _bridgePicked is { } held)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                    _bridgeDragAt = Dragged(dragged, held.Part, dragged.Along.Nearest(source.ToRoute(ground.X, ground.Z)).S);
                return true;
            }

            var s = _bridgeDragAt.Value;
            _bridgeDragAt = null;
            var part = held.Part;
            _bridgePicked = (held.Run, s, part);
            if (part.End)
                SetBridge(dragged, part.Far ? dragged.From : s, part.Far ? s : dragged.To, dragged.Along.Piers);
            else
            {
                var shares = dragged.Piers.ToArray();
                shares[part.Pier] = (s - dragged.From) / (dragged.To - dragged.From);
                SetBridge(dragged, dragged.From, dragged.To, [.. shares.Order()]);
            }

            return true;
        }

        if (picked is not null && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_bridgePicked is { Part.End: false } pier)
                DeletePier(picked, pier.Part.Pier);
            else
                ResetBridge(picked);
            Sfx.Back();
            return true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        var hit = BridgeRings(source, groups, origin, size).Where(r => Distance(r.At, io.MousePos) < S(SpotPixels)).OrderBy(r => Distance(r.At, io.MousePos))
            .Select(r => ((BridgeGroup, BridgePart)?)(r.Group, r.Part)).FirstOrDefault();
        if (hit is not { } ring)
        {
            _bridgePicked = null;
            return false;
        }

        // (Picked; dragged along only with Move.)
        ClearSelection();
        var along = AlongOf(ring.Item1, ring.Item2);
        _bridgePicked = (ring.Item1.Along.Run[0].Segment, along, ring.Item2);
        _bridgeDragAt = PartsMove ? along : null;
        return true;
    }

    /// Where a part of a bridge can be dragged to along Along's run: an end no nearer the other than BridgeShortest (and on its run), a
    /// pier no nearer its neighbours than PierRoom.
    private static double Dragged(BridgeGroup group, BridgePart part, double s)
    {
        var length = group.Along.Run.Max(r => Math.Max(r.S0, r.S1));
        if (part.End)
            return part.Far ? Math.Min(Math.Max(s, group.From + BridgeShortest), length) : Math.Max(Math.Min(s, group.To - BridgeShortest), 0.0);
        var span = group.To - group.From;
        var piers = group.Piers;
        var low = group.From + (part.Pier > 0 ? piers[part.Pier - 1] * span : 0.0) + PierRoom;
        var high = group.From + (part.Pier < piers.Length - 1 ? piers[part.Pier + 1] * span : span) - PierRoom;
        return low < high ? Math.Clamp(s, low, high) : AlongOf(group, part);
    }

    /// A bridge set by hand, as one change to undo: for each of its tracks, its ends where the bridge's are (across from them on its own
    /// run) and its piers (null: still set evenly), in a Bridge object (that track's, if it has one, changed); what it's made of alone
    /// changed (materials), its meshes alone built again.
    private void SetBridge(BridgeGroup group, double from, double to, double[]? piers, BridgeType? type = null,
        (string? Deck, string? Piers, string? Steel)? materials = null)
    {
        var built = type ?? group.Type;
        var made = materials ?? group.Materials;
        BeginChange();
        foreach (var (member, offset) in group.Members.Zip(group.Offsets))
        {
            (double X, double Y, double Z) EndOf(double s)
            {
                var (at, way, _) = group.Along.Point(_world.Track, s);
                var left = JunctionGeometry.LeftOf(way);
                var on = member.Nearest((at.X + left.X * offset, at.Z + left.Z * offset)).S;
                var (point, _, height) = member.Point(_world.Track, on);
                return (point.X, height, point.Z);
            }

            var (a, b) = (EndOf(from), EndOf(to));
            var set = new RouteObject { Kind = ObjectKind.Bridge, Model = "bridge", X = a.X, Y = a.Y, Z = a.Z, EndX = b.X, EndZ = b.Z, Piers = piers, Type = built,
                DeckMaterial = made.Deck, PierMaterial = made.Piers, SteelMaterial = made.Steel };
            if (_world.Track.BridgeObjectOf(member) is { } was)
                _world.Track.Replace(was, set with { Id = was.Id, Tile = Tiles.Under((set.X, set.Z)) });
            else
                _world.Track.PlaceObject(set);
        }

        EndChange();
        // (What it's made of alone changed: only its meshes built again, the ground and track as they are.)
        if (materials is not null && type is null)
            _world.BridgesDue(TilesOf(group));
        else
            _world.TrackbedDue(TilesOf(group));
    }

    /// The tiles a bridge's tracks run through: its ground and its meshes built again with it.
    private static IEnumerable<Tile> TilesOf(BridgeGroup group) => group.Members.SelectMany(m => m.Run.Select(r => r.Segment.Tile)).Distinct();

    /// A pier added in the middle of a bridge's longest span.
    private void AddPier(BridgeGroup group)
    {
        double[] marks = [0.0, .. group.Piers, 1.0];
        var widest = Enumerable.Range(0, marks.Length - 1).MaxBy(k => marks[k + 1] - marks[k]);
        SetBridge(group, group.From, group.To, [.. group.Piers.Append((marks[widest] + marks[widest + 1]) * 0.5).Order()]);
    }

    /// A bridge's pier taken away.
    private void DeletePier(BridgeGroup group, int pier)
    {
        SetBridge(group, group.From, group.To, [.. group.Piers.Where((_, k) => k != pier)]);
        _bridgePicked = null;
    }

    /// A bridge let go back to being found (its Bridge objects taken away), as one change to undo.
    private void ResetBridge(BridgeGroup group)
    {
        BeginChange();
        foreach (var member in group.Members)
            if (_world.Track.BridgeObjectOf(member) is { } was)
                _world.Track.DeleteObject(was);
        EndChange();
        _world.TrackbedDue(TilesOf(group));
        _bridgePicked = null;
    }

    /// The Bridges page's Bridge section, with a bridge's part picked: what it's built as, its tracks and spans; add a pier, take the
    /// picked one away, or let it be found again.
    private void BridgeSection(TerrainSource source, float width)
    {
        if (_bridgePicked is not { } held || Picked(BridgesInView(source)) is not { } group)
            return;
        Section("Bridge");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        var third = new float2((width - S(16f)) / 3f, 0f);
        foreach (var (type, name) in (ReadOnlySpan<(BridgeType, string)>)[(BridgeType.Girder, "Girder"), (BridgeType.PlateGirder, "Plate girder"), (BridgeType.ThroughTruss, "Truss")])
        {
            if (type != BridgeType.Girder)
                ImGui.SameLine();
            if (Segment($"{name}##bridgetype", group.Type == type, third, Accent) && group.Type != type)
                SetBridge(group, group.From, group.To, group.Along.Piers, type);
        }

        var made = group.Materials;
        if (MaterialRow("Deck", "bridgedeck", made.Deck, "Bridge.Deck", ["Concrete", "Masonry"], false, width, out var deck))
            SetBridge(group, group.From, group.To, group.Along.Piers, materials: made with { Deck = deck });
        if (MaterialRow("Piers", "bridgepiers", made.Piers, "Bridge.Piers", ["Concrete", "Masonry"], false, width, out var piers))
            SetBridge(group, group.From, group.To, group.Along.Piers, materials: made with { Piers = piers });
        if (MaterialRow("Steel", "bridgesteel", made.Steel, "Bridge.Steel", ["Metal", "Rust"], false, width, out var steel))
            SetBridge(group, group.From, group.To, group.Along.Piers, materials: made with { Steel = steel });

        var spans = group.Piers.Length + 1;
        ImGui.TextWrapped($"{Distance(group.To - group.From)} · {(group.Members.Count == 1 ? "1 track" : $"{group.Members.Count} tracks")} · {spans} {(spans == 1 ? "span" : "spans")}");
        if (Segment("Add pier##bridge", false, half, Accent))
            AddPier(group);
        ImGui.SameLine();
        ImGui.BeginDisabled(held.Part.End);
        if (Segment("Delete pier##bridge", false, half, Accent))
            DeletePier(group, held.Part.Pier);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(group.Members.All(m => _world.Track.BridgeObjectOf(m) is null));
        if (Segment("Reset to automatic##bridge", false, new float2(width, 0f), Accent))
            ResetBridge(group);
        ImGui.EndDisabled();
    }

    /// The bridges' rings on the Edit page (the picked one white, and the picked bridge's deck); a part being dragged, where it's got to, and the bridge's deck from end
    /// to end as it'd be.
    private void DrawBridgeRings(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var groups = BridgesInView(source);
        // (The picked one's deck from end to end, white, but while an end's dragged: that's drawn as it'd be, below.)
        if (Picked(groups) is { } chosen && _bridgePicked is { } pick && !(pick.Part.End && _bridgeDragAt is not null))
        {
            float2? before = null;
            for (var k = 0; k <= 32; k++)
            {
                var p = Project(RingOf(source, chosen, chosen.From + (chosen.To - chosen.From) * k / 32.0), origin, size);
                if (p is { } q && before is { } l)
                    draw.AddLine(l, q, Rgba.White.WithAlpha(0.9f), S(3f));
                before = p;
            }
        }

        foreach (var (group, part, at) in BridgeRings(source, groups, origin, size))
        {
            var mine = _bridgePicked is { } held && group == Picked(groups) && held.Part == part;
            if (!mine || _bridgeDragAt is null)
                RingDot(draw, at, mine, part.End);
        }

        if (_bridgeDragAt is not { } s || _bridgePicked is not { } dragged || Picked(groups) is not { } group2)
            return;
        var (from, to) = dragged.Part is { End: true, Far: false } ? (s, group2.To) : dragged.Part is { End: true, Far: true } ? (group2.From, s) : (group2.From, group2.To);
        float2? last = null;
        for (var k = 0; k <= 32; k++)
        {
            var p = Project(RingOf(source, group2, from + (to - from) * k / 32.0), origin, size);
            if (p is { } q && last is { } l)
                draw.AddLine(l, q, Rgba.White.WithAlpha(0.8f), S(2f));
            last = p;
        }

        if (Project(RingOf(source, group2, s), origin, size) is { } ring)
            RingDot(draw, ring, true, dragged.Part.End);
    }
}
