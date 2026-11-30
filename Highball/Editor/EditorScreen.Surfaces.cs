using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Roads window's Surfaces page: paved surfaces laid by their outline (World.RoadArea: a parking lot, a yard). Lay: each click a
/// corner, snapped to a road's node or a crossing road's end (at its height), another surface's corner, or a guides' junction, else on
/// the ground; a click on the first corner again (or Enter) lays it, with three or more, as one change to undo; Backspace takes the last
/// corner off, Delete lets it go. Edit: a click inside one selects it, its corners ringed; a corner dragged moves it (snapped as laying
/// does), set once let go, as one change; Delete takes it away; its surface changed in the window, and its parking bays drawn
/// (EditorScreen.Bays). A road laid to a surface's edge joins it (RoadMeshes: kerbs curving into its edge).
public sealed partial class EditorScreen
{
    private bool _surfaceLay = true;
    private string _surfaceKind = "Asphalt";

    /// The corners of the surface being laid so far (the route's metres, each at its height), and where the pointer would put the next.
    private readonly List<(double X, double Y, double Z)> _surfaceCorners = [];
    private (double X, double Y, double Z)? _surfacePointer;

    /// The surface selected, the corner of it being dragged (-1: none) and where it's got to.
    private RoadArea? _selectedArea;
    private int _areaCorner = -1;
    private (double X, double Y, double Z) _areaDragAt;

    private bool OnSurfacesPage => OnRoads && _roadsPage == RoadsPage.Surfaces;

    /// The surfaces near a tile as the trackbed shapes the ground under them (those filed in it and the tiles round it).
    private List<Trackbed.Area> AreasNear(Tile tile)
    {
        var areas = new List<Trackbed.Area>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                _roadNetwork.EnsureLoaded(round);
                if (_roadNetwork.TileAreas.TryGetValue(round, out var filed))
                    areas.AddRange(filed.Where(a => a.Corners.Length >= 3).Select(RoadMeshes.BedOf));
            }

        return areas;
    }

    /// The Surfaces page's settings: laying, the surface laid in; editing, the selected surface (how many corners and how big) and its
    /// surface.
    private void DrawSurfacesPage(float width)
    {
        var surfaces = Crossings.Roads.Select(r => r.Name).ToArray();
        if (_surfaceLay)
        {
            Choice("Surface", "##surfacekind", surfaces, ref _surfaceKind, width);
            return;
        }

        if (_selectedArea is not { } area || !_roadNetwork.Areas.ContainsKey(area.Id))
            return;
        var size = 0.0;
        for (int i = 0, j = area.Corners.Length - 1; i < area.Corners.Length; j = i++)
            size += area.Corners[j].X * area.Corners[i].Z - area.Corners[i].X * area.Corners[j].Z;
        Section("Selected");
        ImGui.TextColored(TextDim.Float4, $"{area.Corners.Length} corners · {RailWerkz.Core.Settings.Units.Area(Math.Abs(size) * 0.5)}");
        var surface = area.Surface;
        if (Choice("Surface", "##surfaceedit", surfaces, ref surface, width) && surface != area.Surface)
        {
            BeginChange();
            _roadNetwork.SetArea(area, area.Look with { Surface = surface });
            EndChange();
        }

        if (area.Surface != "Dirt")
            BaySettings(area, width);
    }

    /// Where the pointer would put a surface's corner: on a road's node or a crossing road's end (at its height), on a surface's corner
    /// (but the one being dragged), on a guides' junction, else on the ground under it.
    private (double X, double Y, double Z)? SurfaceSnap(TerrainSource source, float2 origin, float2 size, (RoadArea Area, int Corner)? dragging)
    {
        if (_pointerGround is not { } ground)
            return null;
        var mouse = ImGui.GetIO().MousePos;
        var groundAt = GroundAtRoute(source);
        if (RoadEndUnderPointer(mouse, source, origin, size) is { } end)
            return (end.At.X, end.Node?.Y ?? CrossingEndHeight(end.At) ?? groundAt(end.At.X, end.At.Z), end.At.Z);
        var here = ToRoute(source, ground.X, ground.Z);
        var nearest = S(RoadSnapPixels);
        (double X, double Y, double Z)? best = null;
        foreach (var area in _roadNetwork.AreasNear(here, 200.0))
            for (var k = 0; k < area.Corners.Length; k++)
                if ((area, k) != dragging && Project(Ground(source, (area.Corners[k].X, area.Corners[k].Z)), origin, size) is { } at &&
                    Distance(at, mouse) is var d && d < nearest)
                    (best, nearest) = (area.Corners[k], d);
        if (best is not null)
            return best;
        if (_renderer is { } renderer && renderer.RoadGuides.JunctionsNear(ground.X, ground.Z, RoadGuideReach)
                .OrderBy(j => (j.X - ground.X) * (j.X - ground.X) + (j.Z - ground.Z) * (j.Z - ground.Z)).Select(j => ((double X, double Z)?)(j.X, j.Z))
                .FirstOrDefault() is { } junction)
        {
            var p = ToRoute(source, junction.X, junction.Z);
            return (p.X, groundAt(p.X, p.Z), p.Z);
        }

        return (here.X, groundAt(here.X, here.Z), here.Z);
    }

    /// The height of a crossing's road's end at a place, if one's there.
    private double? CrossingEndHeight((double X, double Z) at) =>
        _terrain is { } terrain && CrossingEnds(terrain.Source).Where(e => Math.Abs(e.At.X - at.X) + Math.Abs(e.At.Z - at.Z) < OnCrossingEnd)
            .Select(e => (double?)e.Height).FirstOrDefault() is { } h ? h : null;

    /// The place on a surface's edge a road can be laid from or to, near a place (within SurfaceEdgeReach of an edge, a corner within
    /// SurfaceCornerReach taken), with the way out of the surface there (a road laid from it runs straight off it); null with none near.
    private RoadEnd? SurfaceEdgeAt((double X, double Z) p)
    {
        foreach (var area in _roadNetwork.AreasNear(p, SurfaceEdgeReach).Where(a => a.Corners.Length >= 3))
        {
            var (edge, t, at, distance) = Outline.Nearest(area.Corners, p);
            if (distance > SurfaceEdgeReach)
                continue;
            var corner = area.Corners.MinBy(c => (c.X - p.X) * (c.X - p.X) + (c.Z - p.Z) * (c.Z - p.Z));
            if ((corner.X - p.X) * (corner.X - p.X) + (corner.Z - p.Z) * (corner.Z - p.Z) <= SurfaceCornerReach * SurfaceCornerReach)
                at = (corner.X, corner.Z);
            return new RoadEnd(at, null, Outline.Off(area.Corners, edge));
        }

        return null;
    }

    /// How near a surface's edge, and its corner, the pointer has to be for a road to be laid to it (metres).
    private const double SurfaceEdgeReach = 4.0, SurfaceCornerReach = 2.0;

    /// The height of a surface's edge at a road's node on it (within a few centimetres), if it's on one.
    private double? SurfaceEdgeHeight((double X, double Z) at)
    {
        foreach (var area in _roadNetwork.AreasNear(at, 1.0).Where(a => a.Corners.Length >= 3))
            if (Outline.Nearest(area.Corners, at) is { Distance: <= 0.75 } hit)
                return Outline.EdgeHeight(area.Corners, hit.Edge, hit.T);
        return null;
    }

    /// Once a frame in 3D on the Surfaces page: laying, corners clicked down and the surface laid; editing, a surface selected, its
    /// corners dragged, Delete taking it away.
    private void SurfaceInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        if (_selectedArea is { } gone && !_roadNetwork.Areas.ContainsKey(gone.Id))
            (_selectedArea, _areaCorner) = (null, -1);
        if (!_surfaceLay)
        {
            _surfaceCorners.Clear();
            SurfaceEditInput(over, source, origin, size);
            return;
        }

        if (!io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false))
                _surfaceCorners.Clear();
            if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && _surfaceCorners.Count > 0)
                _surfaceCorners.RemoveAt(_surfaceCorners.Count - 1);
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
                LaySurface();
        }

        _surfacePointer = null;
        if (!over || _looking || SurfaceSnap(source, origin, size, null) is not { } p)
            return;
        _surfacePointer = p;
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        // (A click on the first corner again closes it.)
        if (_surfaceCorners.Count >= 3 && Project(Ground(source, (_surfaceCorners[0].X, _surfaceCorners[0].Z)), origin, size) is { } first &&
            Distance(first, io.MousePos) < S(RoadSnapPixels))
        {
            LaySurface();
            return;
        }

        if (_surfaceCorners.Count == 0 || Math.Abs(_surfaceCorners[^1].X - p.X) + Math.Abs(_surfaceCorners[^1].Z - p.Z) > 0.5)
            _surfaceCorners.Add(p);
    }

    /// The surface being laid laid (with three corners or more), as one change to undo; then let go.
    private void LaySurface()
    {
        if (_surfaceCorners.Count < 3)
            return;
        BeginChange();
        _selectedArea = _roadNetwork.AddArea([.. _surfaceCorners], _surfaceKind);
        EndChange();
        _surfaceCorners.Clear();
    }

    /// Editing: a corner of the selected surface dragged, set once let go; Delete takes it away; a press on one of its corners takes it,
    /// else a click inside a surface selects it (or nothing).
    private void SurfaceEditInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (_selectedArea is { } chosen && BayInput(chosen, over, source, origin, size))
            return;
        if (_areaCorner >= 0 && _selectedArea is { } dragged)
        {
            if (SurfaceSnap(source, origin, size, (dragged, _areaCorner)) is { } at)
                _areaDragAt = at;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return;
            var corners = dragged.Corners.ToArray();
            corners[_areaCorner] = _areaDragAt;
            _areaCorner = -1;
            BeginChange();
            _roadNetwork.SetArea(dragged, dragged.Look with { Corners = corners });
            EndChange();
            return;
        }

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && _selectedArea is { } doomed)
        {
            BeginChange();
            _roadNetwork.RemoveArea(doomed);
            EndChange();
            _selectedArea = null;
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _pointerGround is not { } ground)
            return;
        if (_selectedArea is { } selected)
            for (var k = 0; k < selected.Corners.Length; k++)
                if (Project(Ground(source, (selected.Corners[k].X, selected.Corners[k].Z)), origin, size) is { } at && Distance(at, io.MousePos) < S(RoadSnapPixels))
                {
                    (_areaCorner, _areaDragAt) = (k, selected.Corners[k]);
                    return;
                }

        var p = ToRoute(source, ground.X, ground.Z);
        ClearSelection();
        _selectedArea = _roadNetwork.AreasNear(p, 0.0).FirstOrDefault(a => Outline.Contains(a.Corners, p));
        (_selectedBay, _bayEnd, _bayDrawing, _bayStart) = (-1, -1, false, null);
    }

    /// The Surfaces page drawn: each surface's outline near the camera (the one selected white, its corners ringed, a corner being dragged
    /// where it's got to); laying, the corners so far joined, on to the pointer, faint, and the pointer's ring.
    private void DrawSurfaces(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Loop(IReadOnlyList<(double X, double Y, double Z)> ring, bool closed, Rgba color, float thickness)
        {
            for (var k = 0; k + (closed ? 0 : 1) < ring.Count; k++)
            {
                var (a, b) = (ring[k], ring[(k + 1) % ring.Count]);
                DrawPart(draw, source, TrackPart.Straight((a.X, a.Z), (b.X, b.Z)), origin, size, color, thickness);
            }
        }

        var centre = ToRoute(source, _camera.X, _camera.Z);
        foreach (var area in _roadNetwork.AreasNear(centre, 1500.0))
        {
            var picked = ReferenceEquals(area, _selectedArea);
            var ring = picked && _areaCorner >= 0 ? area.Corners.Select((c, k) => k == _areaCorner ? _areaDragAt : c).ToArray() : area.Corners;
            Loop(ring, true, picked ? Rgba.White : NodeColor, S(picked ? 3f : 2f));
            if (picked && !_surfaceLay)
            {
                for (var k = 0; k < ring.Length; k++)
                    if (Project(Ground(source, (ring[k].X, ring[k].Z)), origin, size) is { } at)
                        RingDot(draw, at, k == _areaCorner, false);
                DrawBays(draw, area, source, origin, size);
            }
        }

        if (!_surfaceLay)
            return;
        var laying = new List<(double X, double Y, double Z)>(_surfaceCorners);
        if (_surfacePointer is { } p)
            laying.Add(p);
        Loop(laying, false, Rgba.White.WithAlpha(0.8f), S(3f));
        foreach (var corner in _surfaceCorners)
            if (Project(Ground(source, (corner.X, corner.Z)), origin, size) is { } at)
                RingDot(draw, at, false, true, 0.8f);
        if (_surfacePointer is { } pointer && Project(Ground(source, (pointer.X, pointer.Z)), origin, size) is { } pointerAt)
            RingDot(draw, pointerAt, false, false, 0.8f);
    }
}
