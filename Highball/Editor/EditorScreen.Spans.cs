using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Bridge span page (TrackNetwork.IsSpan). Placing: its options band sets what a new span's built as and
/// how many tracks wide, and two clicks across a gap, one at each abutment, lay one (its deck at the ground's height between them; Esc
/// lets go of the first). Each span's line, its ends' and piers' rings drawn; a click on a ring picks that part (with Move, a press drags
/// it: an end anywhere, a pier along it between its neighbours; an end picked with Move has two arrows, north and east, as a placed
/// object's (ObjectGizmo), each dragging it along that line only), with Select a click on its deck picks it, as one does anywhere in the
/// view. Picked, the Inspector's Bridge span section changes it. Track laid over a span is carried by it (BridgeMeshes.Span builds it to
/// fit).
public sealed partial class EditorScreen
{
    /// The first end of a span being laid (the route's metres, the ground's height there); the span picked (its id and tile) and its
    /// part; where a dragged part has got to (the route's metres).
    private (double X, double Y, double Z)? _spanStart;
    private (int Id, Tile Tile, BridgePart Part)? _spanPicked;
    private (double X, double Z)? _spanDragTo;

    /// The picked end's arrow being dragged (North or East; None: none, or the ring's dragged), and where along its line it was taken.
    private GizmoHandle _spanArrow;
    private double _spanArrowGrab;

    /// The picked span's picked end, while Move's on: where it is, and so where its arrows are.
    private (double X, double Z)? SpanArrowsAt(RouteObject? picked) =>
        PartsMove && picked is not null && _spanPicked is { Part.End: true } held && _spanStart is null
            ? held.Part.Far ? (picked.EndX, picked.EndZ) : (picked.X, picked.Z)
            : null;

    /// The picked end's arrow under the pointer (North or East), if one's near enough (not over its ring, which is the ring's).
    private GizmoHandle SpanArrowUnder(float2 mouse, (double X, double Z) at, TerrainSource source, float2 origin, float2 size)
    {
        if (Gizmo(source, at, (0.0, -1.0), origin, size) is not { } arrows || Distance(arrows.Middle, mouse) < S(SpotPixels))
            return GizmoHandle.None;
        var (north, east) = (DistanceToLine(mouse, arrows.Middle, arrows.Forward), DistanceToLine(mouse, arrows.Middle, arrows.Across));
        return Math.Min(north, east) > S(GizmoPickPixels) ? GizmoHandle.None : north <= east ? GizmoHandle.North : GizmoHandle.East;
    }

    /// The line an end's arrow drags it along: north, or east.
    private static (double X, double Z) SpanArrowAxis(GizmoHandle arrow) => arrow == GizmoHandle.North ? (0.0, -1.0) : (1.0, 0.0);

    /// What a new span's built as, and how many tracks wide at what spacing.
    private BridgeType _spanType = BridgeType.Girder;
    private int _spanTracks = 1;
    private float _spanSpacing = 4.2672f;

    /// How far past its outer tracks a span's deck reaches (BridgeMeshes.DeckHalf), metres.
    private const double SpanDeckPast = 2.6;

    /// The spans filed in the tiles of the track on screen.
    private List<RouteObject> SpansInView()
    {
        var found = new List<RouteObject>();
        foreach (var tile in _visibleSegments.Select(s => s.Tile).Distinct())
            if (_world.Track.TileObjects.TryGetValue(tile, out var objects))
                found.AddRange(objects.Values.Where(TrackNetwork.IsSpan));
        return found;
    }

    private RouteObject? SpanPicked() =>
        _spanPicked is { } p && _world.Track.TileObjects.TryGetValue(p.Tile, out var objects) && objects.TryGetValue(p.Id, out var span) &&
        TrackNetwork.IsSpan(span)
            ? span
            : null;

    private static double SpanLength(RouteObject span) =>
        Math.Sqrt((span.EndX - span.X) * (span.EndX - span.X) + (span.EndZ - span.Z) * (span.EndZ - span.Z));

    /// A span's piers (shares of the way from its first end), as set or evenly.
    private static double[] SpanPiers(RouteObject span) => span.Piers ??
        BridgeGroup.Even(SpanLength(span), span.Type == BridgeType.PlateGirder ? BridgeGroup.PlateSpanMost : TrackNetwork.BridgeSpanMost);

    /// So far along a span (a share of the way), in the route's metres.
    private static (double X, double Z) SpanPoint(RouteObject span, double share) =>
        (span.X + (span.EndX - span.X) * share, span.Z + (span.EndZ - span.Z) * share);

    /// A span's parts and where along it each is.
    private static IEnumerable<(BridgePart Part, double Share)> SpanParts(RouteObject span)
    {
        yield return (BridgePart.First, 0.0);
        yield return (BridgePart.Last, 1.0);
        var piers = SpanPiers(span);
        for (var k = 0; k < piers.Length; k++)
            yield return (BridgePart.PierOf(k), piers[k]);
    }

    /// Where a place along a span is on screen, on its deck.
    private float2? SpanOnScreen(TerrainSource source, RouteObject span, (double X, double Z) p, float2 origin, float2 size)
    {
        var (x, z) = source.FromRoute(p);
        return Project((x, span.Y, z), origin, size);
    }

    /// The span whose deck is under the pointer (as wide as its tracks set, at its own height), if one is.
    private RouteObject? BridgeSpanUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        foreach (var span in SpansInView())
        {
            var length = SpanLength(span);
            if (length < 1.0)
                continue;
            var way = ((span.EndX - span.X) / length, (span.EndZ - span.Z) / length);
            var side = JunctionGeometry.LeftOf(way);
            var half = Math.Max(span.Tracks - 1, 0) * span.Spacing * 0.5 + SpanDeckPast;
            var corners = new[] { (0.0, -half), (1.0, -half), (1.0, half), (0.0, half) }
                .Select(c => SpanPoint(span, c.Item1) is var p ? SpanOnScreen(source, span, (p.X + side.X * c.Item2, p.Z + side.Z * c.Item2), origin, size) : null).ToArray();
            if (corners.Any(c => c is null))
                continue;
            var quad = corners.Select(c => c!.Value).ToArray();
            static float Cross(float2 a, float2 b, float2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            var signs = Enumerable.Range(0, 4).Select(i => Cross(quad[i], quad[(i + 1) % 4], mouse)).ToArray();
            if (signs.All(s => s >= 0f) || signs.All(s => s <= 0f))
                return span;
        }

        return null;
    }

    /// The tiles round a span: its ground and bridges built again with it.
    private static IEnumerable<Tile> TilesRound(RouteObject span)
    {
        foreach (var tile in new[] { Tiles.Under((span.X, span.Z)), Tiles.Under((span.EndX, span.EndZ)) }.Distinct())
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    yield return new Tile(tile.I + di, tile.J + dj);
    }

    /// A span's change made, as one change to undo, its tiles built again.
    private void ChangeSpan(RouteObject? was, RouteObject? now)
    {
        BeginChange();
        if (was is not null && now is not null)
        {
            now = now with { Tile = Tiles.Under((now.X, now.Z)) };
            _world.Track.Replace(was, now);
        }
        else if (was is not null)
            _world.Track.RemoveObject(was);
        else if (now is not null)
            now = _world.Track.PlaceObject(now);
        EndChange();
        var tiles = new HashSet<Tile>();
        foreach (var span in new[] { was, now })
            if (span is not null)
                tiles.UnionWith(TilesRound(span));
        _world.TrackbedDue(tiles);
        _world.BridgesDue(tiles);
        _spanPicked = now is null ? null : (now.Id, now.Tile, _spanPicked?.Part ?? BridgePart.First);
    }

    /// Once a frame on the Bridge span page.
    private void SpanInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var picked = SpanPicked();
        if (picked is null)
            (_spanPicked, _spanDragTo, _spanArrow) = (null, null, GizmoHandle.None);

        if (_spanDragTo is not null && picked is { } dragged && _spanPicked is { } held)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                {
                    var p = source.ToRoute(ground.X, ground.Z);
                    // (An arrow's drag: only along its line, from where the end was.)
                    if (_spanArrow != GizmoHandle.None && held.Part.End)
                    {
                        var axis = SpanArrowAxis(_spanArrow);
                        (double X, double Z) from = held.Part.Far ? (dragged.EndX, dragged.EndZ) : (dragged.X, dragged.Z);
                        var along = (p.X - from.X) * axis.X + (p.Z - from.Z) * axis.Z - _spanArrowGrab;
                        p = (from.X + axis.X * along, from.Z + axis.Z * along);
                    }

                    _spanDragTo = SpanDragged(dragged, held.Part, p);
                }

                _structureClicked = true;
                return;
            }

            var to = _spanDragTo.Value;
            (_spanDragTo, _spanArrow) = (null, GizmoHandle.None);
            if (held.Part.End)
            {
                var moved = held.Part.Far ? dragged with { EndX = to.X, EndZ = to.Z } : dragged with { X = to.X, Z = to.Z };
                if (SpanLength(moved) >= BridgeShortest)
                    ChangeSpan(dragged, moved with { Piers = null });
            }
            else
            {
                var piers = SpanPiers(dragged);
                piers[held.Part.Pier] = Along((dragged.X, dragged.Z), (dragged.EndX, dragged.EndZ), to);
                ChangeSpan(dragged, dragged with { Piers = [.. piers.Order()] });
            }

            _structureClicked = true;
            return;
        }

        if (picked is not null && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            if (_spanPicked is { Part.End: false } pier)
                DeleteSpanPier(picked, pier.Part.Pier);
            else
                ChangeSpan(picked, null);
            Sfx.Back();
            return;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        // (The picked end's arrows first: one taken, the end dragged along it.)
        if (SpanArrowsAt(picked) is { } end && SpanArrowUnder(io.MousePos, end, source, origin, size) is var arrow and not GizmoHandle.None
            && Pick(io.MousePos, origin, size, source) is { } grabbed)
        {
            var p = source.ToRoute(grabbed.X, grabbed.Z);
            var axis = SpanArrowAxis(arrow);
            (_spanArrow, _spanArrowGrab, _spanDragTo) = (arrow, (p.X - end.X) * axis.X + (p.Z - end.Z) * axis.Z, end);
            _structureClicked = true;
            return;
        }

        // (A part's ring next: picked, and with Move dragged.)
        if (_spanStart is null)
            foreach (var span in SpansInView())
                foreach (var (part, share) in SpanParts(span))
                {
                    var p = SpanPoint(span, share);
                    if (SpanOnScreen(source, span, p, origin, size) is not { } at || Distance(at, io.MousePos) >= S(SpotPixels))
                        continue;
                    ClearSelection();
                    _spanPicked = (span.Id, span.Tile, part);
                    _spanDragTo = PartsMove ? p : null;
                    _structureClicked = true;
                    return;
                }

        // (Selecting: a click on a deck picks it; anywhere else is Select's.)
        if (_selectMode)
        {
            if (BridgeSpanUnderPointer(io.MousePos, source, origin, size) is { } under)
            {
                ClearSelection();
                _spanPicked = (under.Id, under.Tile, BridgePart.First);
                _structureClicked = true;
            }
            else
                _spanPicked = null;
            return;
        }

        if (Pick(io.MousePos, origin, size, source) is not { } pressed)
            return;
        _structureClicked = true;
        var at2 = source.ToRoute(pressed.X, pressed.Z);
        if (_spanStart is not { } start)
        {
            _spanPicked = null;
            _spanStart = (at2.X, pressed.Y, at2.Z);
            return;
        }

        if (Math.Sqrt((at2.X - start.X) * (at2.X - start.X) + (at2.Z - start.Z) * (at2.Z - start.Z)) < BridgeShortest)
            return;
        _spanStart = null;
        ChangeSpan(null, new RouteObject { Kind = ObjectKind.Bridge, Model = TrackNetwork.SpanModel, X = start.X, Y = (start.Y + pressed.Y) * 0.5, Z = start.Z,
            EndX = at2.X, EndZ = at2.Z, Type = _spanType, Tracks = _spanTracks, Spacing = _spanSpacing });
    }

    /// Where a part of a span can be dragged to: an end anywhere (no nearer the other than BridgeShortest), a pier along it no nearer its
    /// neighbours (or an end) than PierRoom.
    private static (double X, double Z) SpanDragged(RouteObject span, BridgePart part, (double X, double Z) p)
    {
        if (part.End)
        {
            (double X, double Z) other = part.Far ? (span.X, span.Z) : (span.EndX, span.EndZ);
            var apart = Math.Sqrt((p.X - other.X) * (p.X - other.X) + (p.Z - other.Z) * (p.Z - other.Z));
            return apart >= BridgeShortest ? p : part.Far ? (span.EndX, span.EndZ) : (span.X, span.Z);
        }

        var piers = SpanPiers(span);
        var room = PierRoom / Math.Max(SpanLength(span), 1e-9);
        var low = (part.Pier > 0 ? piers[part.Pier - 1] : 0.0) + room;
        var high = (part.Pier < piers.Length - 1 ? piers[part.Pier + 1] : 1.0) - room;
        var share = Along((span.X, span.Z), (span.EndX, span.EndZ), p);
        return SpanPoint(span, low < high ? Math.Clamp(share, low, high) : piers[part.Pier]);
    }

    /// A pier added in the middle of a span's longest stretch between piers.
    private void AddSpanPier(RouteObject span)
    {
        var ends = SpanPiers(span).Prepend(0.0).Append(1.0).ToList();
        var longest = Enumerable.Range(0, ends.Count - 1).MaxBy(i => ends[i + 1] - ends[i]);
        ChangeSpan(span, span with { Piers = [.. SpanPiers(span).Append((ends[longest] + ends[longest + 1]) * 0.5).Order()] });
    }

    private void DeleteSpanPier(RouteObject span, int pier)
    {
        ChangeSpan(span, span with { Piers = [.. SpanPiers(span).Where((_, k) => k != pier)] });
        _spanPicked = (_spanPicked!.Value.Id, _spanPicked.Value.Tile, BridgePart.First);
    }

    /// Each span's line at its deck's height and its parts' rings (the picked one's white; a dragged part where it's got to); the span
    /// being laid, from its first end to the pointer.
    private void DrawSpans(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var picked = SpanPicked();
        foreach (var span in SpansInView())
        {
            var mine = picked is not null && span.Id == picked.Id;
            (double X, double Z) a = (span.X, span.Z), b = (span.EndX, span.EndZ);
            if (mine && _spanDragTo is { } to && _spanPicked is { Part.End: true } held)
                (a, b) = held.Part.Far ? (a, to) : (to, b);
            if (SpanOnScreen(source, span, a, origin, size) is { } p0 && SpanOnScreen(source, span, b, origin, size) is { } p1)
                draw.AddLine(p0, p1, (mine ? Rgba.White : Accent).WithAlpha(0.9f), S(3f));
            foreach (var (part, share) in SpanParts(span))
            {
                var here = part.End ? part.Far ? b : a : SpanPoint(span, share);
                var held2 = mine && _spanPicked is { } h && h.Part == part;
                if (held2 && _spanDragTo is { } moved && !part.End)
                    here = moved;
                if (SpanOnScreen(source, span, here, origin, size) is { } ring)
                    RingDot(draw, ring, held2, part.End);
            }
        }

        // (The picked end's arrows, where it's being dragged to: the one taken, or under the pointer, lit.)
        if (SpanArrowsAt(picked) is { } end)
        {
            var at = _spanDragTo ?? end;
            if (Gizmo(source, at, (0.0, -1.0), origin, size) is { } arrows)
            {
                var under = _spanDragTo is null ? SpanArrowUnder(ImGui.GetIO().MousePos, end, source, origin, size) : _spanArrow;
                Arrow(draw, arrows.Middle, arrows.Forward, ForwardColor, under == GizmoHandle.North);
                Arrow(draw, arrows.Middle, arrows.Across, AcrossColor, under == GizmoHandle.East);
            }
        }

        if (_spanStart is not { } start || Pick(ImGui.GetIO().MousePos, origin, size, source) is not { } pointer)
            return;
        var (sx, sz) = source.FromRoute((start.X, start.Z));
        if (Project((sx, start.Y, sz), origin, size) is { } from && Project(pointer, origin, size) is { } there)
        {
            draw.AddLine(from, there, Rgba.White.WithAlpha(0.8f), S(3f));
            RingDot(draw, from, true);
        }
    }

    /// Type, and tracks and their spacing: the options band's while placing, the Inspector's for one picked. Whether the type or tracks
    /// changed.
    private bool SpanOptions(ref BridgeType type, ref int tracks, ref float spacing, float width, string id)
    {
        Section("Type");
        var changed = BridgeTypes(ref type, width, id);
        Section("Tracks");
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(8f)));
        var eighth = new float2((width - S(28f)) / 8f, 0f);
        for (var n = 1; n <= 8; n++)
        {
            if (n > 1)
                ImGui.SameLine();
            if (Segment($"{n}##{id}tracks", tracks == n, eighth, Accent) && tracks != n)
                (tracks, changed) = (n, true);
        }

        ImGui.PopStyleVar();
        SpacingSlider($"##{id}", ref spacing, tracks > 1, width);
        return changed;
    }

    /// The types a bridge span or a bridge outline can be, one lit. Whether another was picked.
    private static bool BridgeTypes(ref BridgeType type, float width, string id)
    {
        var changed = false;
        var third = new float2((width - S(10f)) / 3f, 0f);
        foreach (var (each, name) in (ReadOnlySpan<(BridgeType, string)>)[(BridgeType.Girder, "Girder"), (BridgeType.PlateGirder, "Plate girder"), (BridgeType.ThroughTruss, "Truss")])
        {
            if (each != BridgeType.Girder)
                ImGui.SameLine();
            if (Segment($"{name}##{id}type", type == each, third, Accent) && type != each)
                (type, changed) = (each, true);
        }

        return changed;
    }

    /// The Bridge span page's options band while placing: what a new span's built as, and its tracks; and the Bridge outline page's, its type.
    private void DrawSpanWindow()
    {
        if (_structuresPage is not (StructuresPage.Spans or StructuresPage.Outlines) || _selectMode)
            return;
        var width = S(340f);
        var outline = _structuresPage == StructuresPage.Outlines;
        if (!BeginToolWindow(outline ? "Bridge outline" : "Bridge span", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        if (outline)
        {
            Section("Type");
            BridgeTypes(ref _outlineType, width, "outlinenew");
        }
        else
            SpanOptions(ref _spanType, ref _spanTracks, ref _spanSpacing, width, "spannew");
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// The Bridge span section, with a span picked: its type and tracks, what it's made of, its length and spans; add a pier, take the
    /// picked one away, or the span.
    private float? _spanSpacingHeld;

    private void SpanSection(float width)
    {
        if (SpanPicked() is not { } span || _spanPicked is not { } held)
            return;
        Section("Bridge span");
        var (type, tracks) = (span.Type, Math.Max(span.Tracks, 1));
        var stored = (float)(span.Spacing > 0.0 ? span.Spacing : _turnoutSpacing);
        var spacing = _spanSpacingHeld ?? stored;
        if (SpanOptions(ref type, ref tracks, ref spacing, width, "spanpicked"))
            ChangeSpan(span, span with { Type = type, Tracks = tracks, Spacing = stored, Piers = type != span.Type ? null : span.Piers });
        // (The spacing set once the slider's let go: one change to undo.)
        else if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _spanSpacingHeld = spacing != stored ? spacing : _spanSpacingHeld;
        else if (_spanSpacingHeld is { } set)
        {
            _spanSpacingHeld = null;
            ChangeSpan(span, span with { Tracks = tracks, Spacing = set });
        }

        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (MaterialRow("Deck", "spandeck", span.DeckMaterial, "Bridge.Deck", ["Concrete", "Masonry"], false, width, out var deck))
            ChangeSpan(span, span with { DeckMaterial = deck });
        if (MaterialRow("Piers", "spanpiers", span.PierMaterial, "Bridge.Piers", ["Concrete", "Masonry"], false, width, out var piers))
            ChangeSpan(span, span with { PierMaterial = piers });
        if (MaterialRow("Steel", "spansteel", span.SteelMaterial, "Bridge.Steel", ["Metal", "Rust"], false, width, out var steel))
            ChangeSpan(span, span with { SteelMaterial = steel });

        var spans = SpanPiers(span).Length + 1;
        ImGui.TextWrapped($"{Distance(SpanLength(span))} · {spans} {(spans == 1 ? "span" : "spans")}");
        if (Segment("Add pier##span", false, half, Accent))
            AddSpanPier(span);
        ImGui.SameLine();
        ImGui.BeginDisabled(held.Part.End);
        if (Segment("Delete pier##span", false, half, Accent))
            DeleteSpanPier(span, held.Part.Pier);
        ImGui.EndDisabled();
        if (Segment("Delete span##span", false, new float2(width, 0f), Accent))
            ChangeSpan(span, null);
    }
}
