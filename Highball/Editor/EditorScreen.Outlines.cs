using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Bridge outline page (World.OutlineNetwork). Placing: each click a corner of the bridge's slab; Enter, a
/// double click or a click on the first corner closes it, Backspace takes the last corner off, Esc lets it go. The edges tracks cross are
/// its ends, the rest its sides (with no track, its shortest edge and the one furthest from it are the ends); a click on an edge of the
/// one picked changes it. A corner by a retaining wall's end snaps to it. Selecting: a click on a bridge picks it, on a corner or a pier's
/// ring that too; with Move, a press on one drags it. Delete takes the corner or the pier picked away, or the bridge with neither. The rest
/// is set in the Inspector (OutlineSection).
public sealed partial class EditorScreen
{
    /// The corners of the outline being laid (the route's metres), and the height it's laid at.
    private readonly List<(double X, double Z)> _outlineCorners = [];
    private double _outlineLevel;

    /// What a new outline's built as.
    private BridgeType _outlineType = BridgeType.Girder;

    /// The outline picked (its id), its corner or its pier picked, and where that's being dragged to (the route's metres).
    private int? _outlinePicked, _outlineCorner, _outlinePier;
    private (double X, double Z)? _outlineDragTo;

    /// The least a stretch of an outline's edge can be, and the least two piers can stand apart (metres).
    private const double OutlineEdgeLeast = 0.5, OutlinePiersApart = 3.0;

    private BridgeOutline? OutlinePicked() => _outlinePicked is { } id && _world.Outlines.Items.TryGetValue(id, out var outline) ? outline : null;

    private void ClearOutline() => (_outlinePicked, _outlineCorner, _outlinePier, _outlineDragTo) = (null, null, null, null);

    /// Whether corners make an outline: each of its edges long enough, none crossing another.
    private static bool OutlineFits(IReadOnlyList<(double X, double Z)> corners)
    {
        var n = corners.Count;
        if (n < 3)
            return false;
        static double Turn((double X, double Z) a, (double X, double Z) b, (double X, double Z) c) => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        for (var i = 0; i < n; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % n]);
            if (Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)) < OutlineEdgeLeast)
                return false;
            for (var j = i + 2; j < n; j++)
            {
                if ((j + 1) % n == i)
                    continue;
                var (c, d) = (corners[j], corners[(j + 1) % n]);
                if (Turn(a, b, c) * Turn(a, b, d) <= 0.0 && Turn(c, d, a) * Turn(c, d, b) <= 0.0)
                    return false;
            }
        }

        return Outline.Triangles([.. corners.Select(p => (p.X, 0.0, p.Z))]).Count > 0;
    }

    /// The outline being laid laid, as one change to undo; then picked.
    private void LayOutline(TerrainSource source)
    {
        if (!OutlineFits(_outlineCorners))
            return;
        (double X, double Z)[] corners = [.. _outlineCorners];
        var look = _world.Track.OutlineLook(corners, [.. corners.Select(p => source.FromRoute(p) is var w ? (double)source.HeightAt(w.X, w.Z) : 0.0)]) with { Type = _outlineType };
        _outlineCorners.Clear();
        BeginChange();
        ClearOutline();
        _outlinePicked = _world.Outlines.Add(look).Id;
        EndChange();
    }

    private void ChangeOutline(BridgeOutline outline, DeckLook look)
    {
        BeginChange();
        _world.Outlines.Set(outline, look);
        EndChange();
    }

    private void DeleteOutline(BridgeOutline outline)
    {
        BeginChange();
        _world.Outlines.Remove(outline);
        EndChange();
        ClearOutline();
        Sfx.Back();
    }

    /// A corner added half way along an edge (from the picked corner on; with none picked, the longest), and picked.
    private void AddOutlineCorner(BridgeOutline outline)
    {
        var look = outline.Look;
        var n = look.Corners.Length;
        double Long(int k) => Math.Pow(look.Corners[(k + 1) % n].X - look.Corners[k].X, 2) + Math.Pow(look.Corners[(k + 1) % n].Z - look.Corners[k].Z, 2);
        var after = _outlineCorner ?? Enumerable.Range(0, n).MaxBy(Long);
        var (a, b) = (look.Corners[after], look.Corners[(after + 1) % n]);
        ChangeOutline(outline, look with
        {
            Corners = [.. look.Corners[..(after + 1)], ((a.X + b.X) * 0.5, (a.Z + b.Z) * 0.5), .. look.Corners[(after + 1)..]],
            Ends = [.. look.Ends[..(after + 1)], look.Ends[after], .. look.Ends[(after + 1)..]],
            Heights = [.. look.Heights[..(after + 1)], (look.Heights[after] + look.Heights[(after + 1) % n]) * 0.5, .. look.Heights[(after + 1)..]],
        });
        (_outlineCorner, _outlinePier) = (after + 1, null);
    }

    private void DeleteOutlineCorner(BridgeOutline outline, int corner)
    {
        var look = outline.Look;
        (double X, double Z)[] left = [.. look.Corners.Where((_, k) => k != corner)];
        if (!OutlineFits(left))
            return;
        ChangeOutline(outline, look with { Corners = left, Ends = [.. look.Ends.Where((_, k) => k != corner)], Heights = [.. look.Heights.Where((_, k) => k != corner)] });
        _outlineCorner = null;
    }

    private static (double X, double Z)[] OutlineMoved(DeckLook look, int corner, (double X, double Z) to) => [.. look.Corners.Select((p, k) => k == corner ? to : p)];

    /// A pier added in the middle of the longest span, and picked; and one taken away.
    private void AddOutlinePier(BridgeOutline outline, OutlineDeck deck)
    {
        double[] stops = [0.0, .. deck.Piers.Order(), 1.0];
        var wide = Enumerable.Range(0, stops.Length - 1).MaxBy(k => stops[k + 1] - stops[k]);
        if ((stops[wide + 1] - stops[wide]) * deck.Length < OutlinePiersApart * 2.0)
            return;
        ChangeOutline(outline, outline.Look with { Piers = [.. stops[1..(wide + 1)], (stops[wide] + stops[wide + 1]) * 0.5, .. stops[(wide + 1)..^1]] });
        (_outlinePier, _outlineCorner) = (wide, null);
    }

    private void DeleteOutlinePier(BridgeOutline outline, OutlineDeck deck, int pier)
    {
        ChangeOutline(outline, outline.Look with { Piers = [.. deck.Piers.Order().Where((_, k) => k != pier)] });
        _outlinePier = null;
    }

    /// The share of the way along a deck nearest a place, no nearer its ends or its other piers than two can stand.
    private static double OutlineAlong(OutlineDeck deck, int pier, (double X, double Z) to)
    {
        double[] stops = [0.0, .. deck.Piers.Order(), 1.0];
        var least = OutlinePiersApart / Math.Max(deck.Length, 1.0);
        var (low, high) = (stops[pier] + least, stops[pier + 2] - least);
        return low < high ? Math.Clamp(Along(deck.Middle(0.0), deck.Middle(1.0), to), low, high) : stops[pier + 1];
    }

    /// Where the pointer is for a corner, at a height: on the level there, or on ground nearer than it.
    private (double X, double Z)? OutlinePoint(float2 mouse, double level, TerrainSource source, float2 origin, float2 size)
    {
        var way = Ray(mouse, origin, size);
        var ground = Pick(mouse, origin, size, source);
        var t = Math.Abs(way.Y) > 1e-6 ? (level - _camera.Y) / way.Y : -1.0;
        if (t > 0.0 && t < 4000.0 && (ground is not { } g || t < ((g.X - _camera.X) * way.X + (g.Y - _camera.Y) * way.Y + (g.Z - _camera.Z) * way.Z) / (way.X * way.X + way.Y * way.Y + way.Z * way.Z)))
            return source.ToRoute(_camera.X + way.X * t, _camera.Z + way.Z * t);
        return ground is { } on ? source.ToRoute(on.X, on.Z) : null;
    }

    /// A place at a height, on screen.
    private float2? OutlineOnScreen((double X, double Z) p, double height, TerrainSource source, float2 origin, float2 size) =>
        source.FromRoute(p) is var w ? Project((w.X, height, w.Z), origin, size) : null;

    private IEnumerable<(BridgeOutline Outline, OutlineDeck Deck)> OutlinesInView(TerrainSource source)
    {
        var (x, z) = source.ToRoute(_camera.X, _camera.Z);
        return _world.Outlines.Items.Values.Where(o => _world.Decks.ContainsKey(o.Id) && o.Look.Corners.Any(p => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z) < 1500.0 * 1500.0))
            .Select(o => (o, _world.Decks[o.Id]));
    }

    /// The bridge laid by outline whose deck's under the pointer (nearer than the ground), if one is.
    private int? OutlineUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size) => DeckAt(mouse, source, origin, size)?.Id;

    private (int Id, (double X, double Y, double Z) At)? DeckAt(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_world.Decks.Count == 0)
            return null;
        var way = Ray(mouse, origin, size);
        if (_world.DeckUnder((_camera.X, _camera.Y, _camera.Z), (way.X, way.Y, way.Z), source) is not { } deck)
            return null;
        double Far((double X, double Y, double Z) p) => (p.X - _camera.X) * way.X + (p.Y - _camera.Y) * way.Y + (p.Z - _camera.Z) * way.Z;
        return Pick(mouse, origin, size, source) is { } ground && Far(ground) < Far(deck.At) ? null : deck;
    }

    /// Once a frame on the Bridge outline page.
    private void OutlineInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (_selectMode)
            _outlineCorners.Clear();
        var picked = OutlinePicked();
        var deck = picked is null ? null : _world.Decks.GetValueOrDefault(picked.Id);
        if (picked is null)
            ClearOutline();
        else
        {
            if (_outlineCorner >= picked.Look.Corners.Length)
                (_outlineCorner, _outlineDragTo) = (null, null);
            if (_outlinePier >= (deck?.Piers.Length ?? 0))
                (_outlinePier, _outlineDragTo) = (null, null);
        }

        // (A corner or a pier dragged: only its outline till it's let go.)
        if (_outlineDragTo is { } to && picked is not null && deck is not null)
        {
            _structureClicked = true;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _outlineDragTo = null;
                if (_outlineCorner is { } corner && to != picked.Look.Corners[corner])
                    ChangeOutline(picked, picked.Look with
                    {
                        Corners = OutlineMoved(picked.Look, corner, to),
                        Heights = deck.Tracks.Length > 0 ? picked.Look.Heights
                            : [.. picked.Look.Heights.Select((h, k) => k == corner && source.FromRoute(to) is var w ? source.HeightAt(w.X, w.Z) : h)],
                    });
                else if (_outlinePier is { } pier && OutlineAlong(deck, pier, to) is var share && Math.Abs(share - deck.Piers.Order().ElementAt(pier)) > 1e-4)
                    ChangeOutline(picked, picked.Look with { Piers = [.. deck.Piers.Order().Select((s, k) => k == pier ? share : s)] });
            }
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                if (_outlineCorner is { } corner)
                {
                    var at = WallEndUnder(io.MousePos, null, source, origin, size, false) ?? OutlinePoint(io.MousePos, deck.Height(to.X, to.Z), source, origin, size);
                    if (at is { } there && OutlineFits(OutlineMoved(picked.Look, corner, there)))
                        _outlineDragTo = there;
                }
                else if (_outlinePier is { } pier && OutlinePoint(io.MousePos, deck.Height(to.X, to.Z), source, origin, size) is { } along)
                    _outlineDragTo = deck.Middle(OutlineAlong(deck, pier, along));
            }

            return;
        }

        if (!io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _outlineCorners.Count > 0)
                _outlineCorners.RemoveAt(_outlineCorners.Count - 1);
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
                LayOutline(source);
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _outlineCorners.Count == 0 && picked is not null)
            {
                if (_outlinePier is { } pier && deck is not null)
                    DeleteOutlinePier(picked, deck, pier);
                else if (_outlineCorner is { } corner && picked.Look.Corners.Length > 3)
                    DeleteOutlineCorner(picked, corner);
                else
                {
                    DeleteOutline(picked);
                    return;
                }

                Sfx.Back();
                return;
            }
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;

        // The picked one's corners and piers, then its edges; then the others' corners. (Not half way through laying one.)
        if (_outlineCorners.Count == 0)
        {
            foreach (var (outline, its) in OutlinesInView(source).OrderBy(o => o.Outline.Id != _outlinePicked))
            {
                var mine = outline.Id == _outlinePicked;
                if (!mine && !_selectMode)
                    continue;
                foreach (var (p, corner, pier) in OutlineRings(its).Where(r => mine || r.Corner is not null))
                    if (OutlineOnScreen(p, its.Height(p.X, p.Z), source, origin, size) is { } ring && Distance(ring, io.MousePos) < S(SpotPixels))
                    {
                        ClearSelection();
                        (_outlinePicked, _outlineCorner, _outlinePier, _outlineDragTo) = (outline.Id, corner, pier, PartsMove ? p : null);
                        _structureClicked = true;
                        return;
                    }

                if (!mine)
                    continue;
                for (var k = 0; k < its.Corners.Length; k++)
                {
                    var (a, b) = (its.Corners[k], its.Corners[(k + 1) % its.Corners.Length]);
                    if (OutlineOnScreen(a, its.Height(a.X, a.Z), source, origin, size) is not { } from || OutlineOnScreen(b, its.Height(b.X, b.Z), source, origin, size) is not { } on ||
                        DistanceToLine(io.MousePos, from, on) >= S(WallPickPixels))
                        continue;
                    ChangeOutline(outline, outline.Look with { Ends = [.. outline.Look.Ends.Select((e, m) => m == k ? !e : e)] });
                    _structureClicked = true;
                    return;
                }
            }
        }

        if (_selectMode)
        {
            (_outlineCorner, _outlinePier) = (null, null);
            _outlinePicked = OutlineUnderPointer(io.MousePos, source, origin, size);
            if (_outlinePicked is not null)
            {
                ClearSelection();
                _structureClicked = true;
            }

            return;
        }

        _structureClicked = true;
        if (_outlineCorners.Count >= 3 && (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) ||
            OutlineOnScreen(_outlineCorners[0], _outlineLevel, source, origin, size) is { } start && Distance(start, io.MousePos) < S(SpotPixels)))
        {
            LayOutline(source);
            return;
        }

        if (OutlineNext(io.MousePos, source, origin, size) is not { } next)
            return;
        if (_outlineCorners.Count == 0)
        {
            ClearOutline();
            ClearSelection();
            _outlineLevel = source.FromRoute(next) is var w ? source.HeightAt(w.X, w.Z) : 0.0;
        }

        if (_outlineCorners.Count == 0 || Math.Abs(_outlineCorners[^1].X - next.X) + Math.Abs(_outlineCorners[^1].Z - next.Z) > OutlineEdgeLeast)
            _outlineCorners.Add(next);
    }

    /// Where the next corner would be: a wall's end by the pointer, else the pointer, at the first corner's height.
    private (double X, double Z)? OutlineNext(float2 mouse, TerrainSource source, float2 origin, float2 size) =>
        WallEndUnder(mouse, null, source, origin, size, false) ??
        (_outlineCorners.Count > 0 ? OutlinePoint(mouse, _outlineLevel, source, origin, size) : Pick(mouse, origin, size, source) is { } on ? source.ToRoute(on.X, on.Z) : null);

    /// A deck's corners and its piers, where each is and which.
    private static IEnumerable<((double X, double Z) At, int? Corner, int? Pier)> OutlineRings(OutlineDeck deck)
    {
        for (var k = 0; k < deck.Corners.Length; k++)
            yield return (deck.Corners[k], k, null);
        var piers = deck.Piers.Order().ToArray();
        for (var k = 0; k < piers.Length; k++)
            yield return (deck.Middle(piers[k]), null, k);
    }

    /// Each outline near the camera at its deck's height (its sides solid, its ends dashed; the picked one white, its corners and piers
    /// ringed), and the one being laid, on to the pointer.
    private void DrawOutlines(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Edge((double X, double Z) a, (double X, double Z) b, Func<double, double, double> height, bool end, Rgba color, float thick)
        {
            var steps = end ? Math.Clamp((int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z))), 1, 100) * 2 + 1 : 8;
            for (var n = 0; n < steps; n += end ? 2 : 1)
            {
                (double X, double Z) p = (a.X + (b.X - a.X) * n / steps, a.Z + (b.Z - a.Z) * n / steps), q = (a.X + (b.X - a.X) * (n + 1) / steps, a.Z + (b.Z - a.Z) * (n + 1) / steps);
                if (OutlineOnScreen(p, height(p.X, p.Z), source, origin, size) is { } from && OutlineOnScreen(q, height(q.X, q.Z), source, origin, size) is { } on)
                    draw.AddLine(from, on, color, thick);
            }
        }

        foreach (var (outline, deck) in OutlinesInView(source))
        {
            var mine = outline.Id == _outlinePicked;
            var corners = mine && _outlineDragTo is { } to && _outlineCorner is { } moving ? OutlineMoved(outline.Look, moving, to) : outline.Look.Corners;
            for (var k = 0; k < corners.Length; k++)
                Edge(corners[k], corners[(k + 1) % corners.Length], deck.Height, outline.Look.Ends[k], mine ? Rgba.White : Accent.WithAlpha(0.9f), S(mine ? 3f : 2f));
            foreach (var (at, corner, pier) in OutlineRings(deck))
            {
                var held = mine && (corner is not null && corner == _outlineCorner || pier is not null && pier == _outlinePier);
                var p = held && _outlineDragTo is { } there ? there : at;
                if ((mine || corner is not null) && OutlineOnScreen(p, deck.Height(p.X, p.Z), source, origin, size) is { } ring)
                    RingDot(draw, ring, held, corner is not null);
            }
        }

        if (_outlineCorners.Count == 0)
            return;
        var laying = new List<(double X, double Z)>(_outlineCorners);
        if (OutlineNext(ImGui.GetIO().MousePos, source, origin, size) is { } next)
            laying.Add(next);
        for (var k = 0; k < (laying.Count > 2 ? laying.Count : laying.Count - 1); k++)
            Edge(laying[k], laying[(k + 1) % laying.Count], (_, _) => _outlineLevel, false, Rgba.White.WithAlpha(0.8f), S(3f));
        foreach (var corner in _outlineCorners)
            if (OutlineOnScreen(corner, _outlineLevel, source, origin, size) is { } at)
                RingDot(draw, at, false, true, 0.8f);
    }

    /// The Bridge outline section, with one picked: its length and spans, its type, what it's made of, its corners and piers added or taken away, and
    /// the bridge taken away.
    private void OutlineSection(float width)
    {
        if (OutlinePicked() is not { } outline || !_world.Decks.TryGetValue(outline.Id, out var deck))
            return;
        var look = outline.Look;
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        Section("Bridge outline");
        var spans = deck.Piers.Length + 1;
        ImGui.TextWrapped($"{Distance(deck.Length)} · {spans} {(spans == 1 ? "span" : "spans")}");
        ImGui.BeginDisabled(!deck.Sided);
        var type = deck.Type;
        if (BridgeTypes(ref type, width, "outlinepicked"))
            ChangeOutline(outline, look with { Type = type, Piers = null });
        ImGui.EndDisabled();
        if (MaterialRow("Deck", "outlinedeck", look.DeckMaterial, "Bridge.Deck", ["Concrete", "Masonry"], false, width, out var concrete))
            ChangeOutline(outline, look with { DeckMaterial = concrete });
        if (MaterialRow("Piers", "outlinepiers", look.PierMaterial, "Bridge.Piers", ["Concrete", "Masonry"], false, width, out var pier))
            ChangeOutline(outline, look with { PierMaterial = pier });
        if (MaterialRow("Steel", "outlinesteel", look.SteelMaterial, "Bridge.Steel", ["Metal", "Rust"], false, width, out var steel))
            ChangeOutline(outline, look with { SteelMaterial = steel });

        if (Segment("Add corner##outline", false, half, Accent))
            AddOutlineCorner(outline);
        ImGui.SameLine();
        ImGui.BeginDisabled(_outlineCorner is null || look.Corners.Length <= 3);
        if (Segment("Delete corner##outline", false, half, Accent) && _outlineCorner is { } corner)
            DeleteOutlineCorner(outline, corner);
        ImGui.EndDisabled();
        if (Segment("Add pier##outline", false, half, Accent))
            AddOutlinePier(outline, deck);
        ImGui.SameLine();
        ImGui.BeginDisabled(_outlinePier is null);
        if (Segment("Delete pier##outline", false, half, Accent) && _outlinePier is { } doomed)
            DeleteOutlinePier(outline, deck, doomed);
        ImGui.EndDisabled();
        if (Segment("Delete bridge##outline", false, new float2(width, 0f), Accent))
            DeleteOutline(outline);
    }
}
