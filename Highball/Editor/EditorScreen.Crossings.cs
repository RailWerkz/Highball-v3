using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Roads tool: grade crossings (World.Crossings), laid out as the other tools (Place or Edit across the top, then its own).
///
/// Placing: wherever an OpenStreetMap road (a tile's Roads.bin) crosses laid track there's a ring; a click on one puts a crossing
/// there, its road running as OpenStreetMap's does, as wide as its kind. Anywhere else on the track, a press and a drag the way the
/// road's to run puts one down where it was pressed (a click alone: square to the track). Each is one change to undo, with its
/// surface, what warns of it and how far its road runs on as the window has them.
///
/// Editing: a click on a crossing's ring selects it; the window changes it (each change one to undo), Delete or Backspace takes it
/// away.
///
/// The crossings are laid out again from the track whenever the network changes (CrossingLayouts), drawn (CrossingMeshes) and their
/// roads given to the trackbed to shape the ground under (Trackbed.Road).
public sealed partial class EditorScreen
{
    /// Whether the Roads tool places crossings (or edits those there); what a new one's panels are, what warns of it and how far its
    /// road runs on past the tracks (metres).
    private bool _roadsPlace = true;
    private string _crossingSurface = Crossings.Surfaces[0], _crossingWarning = Crossings.Warnings[0];
    private float _crossingApproach = (float)Crossings.DefaultApproach;

    /// A selected crossing's road width, approach and heading as their sliders are being dragged (put in when they're let go).
    private float _crossingWidthEdit, _crossingApproachEdit, _crossingHeadingEdit;

    /// Where an OpenStreetMap road crosses laid track: the place, the way the road runs (bearing), its kind (the Tiles window's).
    private sealed record RoadSpot(double X, double Z, double Heading, int Kind);

    /// Each tile's OpenStreetMap roads (read once), and the places they cross its track (worked out again when the track changes).
    private readonly Dictionary<Tile, List<TileWay>> _roadWays = [];
    private readonly Dictionary<Tile, (int Version, List<RoadSpot> Spots)> _roadSpots = [];

    /// The ring under the pointer, if one is; the place on the track under it (and the way the track runs there), if it's near one;
    /// where a drag started on the track, if one has.
    private RoadSpot? _spotHovered;
    private ((double X, double Z) At, (double X, double Z) Way)? _crossingGhost, _crossingDrag;

    /// The crossings laid out as the network was when they were (its Version), by id (null where one has no track at its place).
    private readonly Dictionary<int, CrossingLayout?> _crossingLayouts = [];
    private int _crossingsLaid = -1, _crossingsShown = -1;

    /// How far from the camera rings are looked for (metres); how near the pointer has to be to one on screen (pixels); how near an
    /// existing crossing hides one (metres); how far a press has to be dragged to set the road's way (metres).
    private const double SpotReach = 3000.0, SpotHidden = 15.0, DragLeast = 2.0;
    private const float SpotPixels = 14f;

    /// A road laid by hand's width: a local street's.
    private const double HandWidth = 7.3;

    private bool OnRoads => _tool == Tool.Roads;

    /// Whether an object's a crossing that's still there as it was.
    private bool CrossingKept() => ObjectKept() && _selectedObject is { Kind: ObjectKind.Crossing };

    /// Every crossing laid out from the network as it is now (again only when it's changed since).
    private IEnumerable<CrossingLayout> CrossingLayouts(TerrainSource source)
    {
        if (_crossingsLaid != _network.Version)
        {
            _crossingsLaid = _network.Version;
            _crossingLayouts.Clear();
            var ground = HeightAt(source);
            foreach (var o in _network.Objects.Values)
                if (o.Kind == ObjectKind.Crossing)
                    _crossingLayouts[o.Id] = Crossings.Lay(o, _network.SegmentsNear, _network.ProfileOf, (x, z) =>
                    {
                        var (wx, wz) = FromRoute(source, (x, z));
                        return source.GroundAt(wx, wz);
                    });
        }

        return _crossingLayouts.Values.OfType<CrossingLayout>();
    }

    /// The crossings' roads near a tile, for its trackbed (those filed in it and the tiles round it).
    private List<Trackbed.Road> CrossingRoadsNear(TerrainSource source, Tile tile) =>
        [.. CrossingLayouts(source).Where(l => Math.Abs(l.Crossing.Tile.I - tile.I) <= 1 && Math.Abs(l.Crossing.Tile.J - tile.J) <= 1).Select(Crossings.RoadBed)];

    /// Once a frame in 3D: the crossings drawn as the network has them, whenever it's changed.
    private void UpdateCrossings(TerrainSource source)
    {
        if (_renderer is not { } renderer || _crossingsShown == _network.Version)
            return;
        var layouts = CrossingLayouts(source).ToList();
        _crossingsShown = _network.Version;
        renderer.Crossings.Set(layouts);
    }

    // --- The window. ---

    /// The Roads window: Crossings, Place or Edit; placing, a new crossing's surface, warning and approach; editing, the selected
    /// one's, its road's width and the way it runs, and its masts' side.
    private void DrawRoadsWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Roads", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        Section("Crossings");
        _roadsPlace = PlaceEditRow("roads", _roadsPlace, width);
        if (_roadsPlace)
        {
            Choice("Surface", "##crossingsurface", Crossings.Surfaces, ref _crossingSurface, width);
            Choice("Warning", "##crossingwarning", Crossings.Warnings, ref _crossingWarning, width);
            Section("Road");
            Slider("##crossingapproach", "Past the tracks", ref _crossingApproach, (float)Crossings.MinApproach, (float)Crossings.MaxApproach, width, "", true,
                v => Units.Length(v));
        }
        else if (CrossingKept() && _selectedObject is { } crossing)
            CrossingSettings(crossing, width);

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// A choice of a few, a row of buttons under a heading; whether it changed.
    private static bool Choice(string title, string id, string[] options, ref string picked, float width)
    {
        Section(title);
        var each = new float2((width - S(8f) * (options.Length - 1)) / options.Length, 0f);
        var changed = false;
        for (var k = 0; k < options.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{options[k]}{id}", picked == options[k], each, Accent) && picked != options[k])
                (picked, changed) = (options[k], true);
        }

        return changed;
    }

    /// The selected crossing's settings, each change put in as one change to undo (a slider's when it's let go).
    private void CrossingSettings(RouteObject crossing, float width)
    {
        var (surface, warning, swap) = (crossing.Surface, crossing.Warning, crossing.Swap);
        if (Choice("Surface", "##selectedsurface", Crossings.Surfaces, ref surface, width))
            ChangeCrossing(crossing, crossing with { Surface = surface });
        if (Choice("Warning", "##selectedwarning", Crossings.Warnings, ref warning, width))
            ChangeCrossing(crossing, crossing with { Warning = warning });
        Section("Masts");
        var before = swap;
        Toggle("##crossingswap", "On the left of the traffic", ref swap, width);
        if (swap != before)
            ChangeCrossing(crossing, crossing with { Swap = swap });

        Section("Road");
        if (!ImGui.IsAnyItemActive())
            (_crossingWidthEdit, _crossingApproachEdit, _crossingHeadingEdit) = ((float)crossing.Width, (float)crossing.Approach, (float)(crossing.Heading % 180.0));
        Slider("##crossingwidth", "Width", ref _crossingWidthEdit, 3f, 20f, width, "", true, v => Units.Length(v));
        if (ImGui.IsItemDeactivated())
            ChangeCrossing(crossing, crossing with { Width = _crossingWidthEdit });
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider("##crossingapproachedit", "Past the tracks", ref _crossingApproachEdit, (float)Crossings.MinApproach, (float)Crossings.MaxApproach, width, "", true,
            v => Units.Length(v));
        if (ImGui.IsItemDeactivated())
            ChangeCrossing(crossing, crossing with { Approach = _crossingApproachEdit });
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider("##crossingheading", "Heading", ref _crossingHeadingEdit, 0f, 180f, width, "0°");
        if (ImGui.IsItemDeactivated())
            ChangeCrossing(crossing, crossing with { Heading = _crossingHeadingEdit });
    }

    /// A crossing changed, as one change to undo; it stays selected.
    private void ChangeCrossing(RouteObject was, RouteObject now)
    {
        BeginChange();
        _network.Replace(was, now);
        EndChange();
        _selectedObject = now;
    }

    // --- Placing and picking. ---

    /// The OpenStreetMap roads of a tile, read the first time they're wanted (none if it has no Roads.bin).
    private List<TileWay> RoadWaysOf(Tile tile)
    {
        if (_roadWays.TryGetValue(tile, out var known))
            return known;
        var path = Path.Combine(TileFiles.FolderOf(tile), "Roads.bin");
        List<TileWay> ways = [];
        try
        {
            if (File.Exists(path))
                ways = TileFiles.ReadWays(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Roads: {TileFiles.NameOf(tile)}: {e.Message}");
        }

        return _roadWays[tile] = ways;
    }

    /// Where a tile's roads cross its track (again once the track's changed): each piece of a road between two of its points walked
    /// along in steps, a crossing where it changes sides of a segment near it, found exactly between.
    private List<RoadSpot> SpotsOf(Tile tile, HashSet<TrackSegment> segments)
    {
        if (_roadSpots.TryGetValue(tile, out var known) && known.Version == _network.Version)
            return known.Spots;
        var spots = new List<RoadSpot>();
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        foreach (var way in RoadWaysOf(tile))
        {
            var p = way.Points;
            for (var k = 0; k + 3 < p.Length; k += 2)
            {
                (double X, double Z) a = (x0 + p[k], z0 - p[k + 1]), b = (x0 + p[k + 2], z0 - p[k + 3]);
                var (dx, dz) = (b.X - a.X, b.Z - a.Z);
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length < 1e-3)
                    continue;
                var middle = ((a.X + b.X) * 0.5, (a.Z + b.Z) * 0.5);
                foreach (var segment in segments)
                {
                    var part = segment.Part;
                    if (part.DistanceTo(middle) > length * 0.5 + 4.0)
                        continue;
                    double Side(double u, out double distance)
                    {
                        var q = (a.X + dx * u, a.Z + dz * u);
                        var t = part.NearestShare(q);
                        var foot = part.At(t);
                        distance = Math.Sqrt((q.Item1 - foot.X) * (q.Item1 - foot.X) + (q.Item2 - foot.Z) * (q.Item2 - foot.Z));
                        var left = JunctionGeometry.LeftOf(part.DirectionAt(t));
                        return (q.Item1 - foot.X) * left.X + (q.Item2 - foot.Z) * left.Z;
                    }

                    var steps = Math.Max(1, (int)Math.Ceiling(length / 2.0));
                    double? last = null;
                    for (var s = 0; s <= steps; s++)
                    {
                        var u = s / (double)steps;
                        var side = Side(u, out var distance);
                        if (distance > 4.0)
                        {
                            last = null;
                            continue;
                        }

                        if (last is { } before && Math.Sign(before) != Math.Sign(side) && side != 0.0)
                        {
                            var (lo, hi) = ((s - 1) / (double)steps, u);
                            for (var n = 0; n < 24; n++)
                            {
                                var mid = (lo + hi) * 0.5;
                                if (Math.Sign(Side(mid, out _)) == Math.Sign(before))
                                    lo = mid;
                                else
                                    hi = mid;
                            }

                            var found = (lo + hi) * 0.5;
                            Side(found, out var off);
                            var at = (X: a.X + dx * found, Z: a.Z + dz * found);
                            if (off < 0.3 && !spots.Any(o => Math.Abs(o.X - at.X) + Math.Abs(o.Z - at.Z) < 3.0))
                                spots.Add(new RoadSpot(at.X, at.Z, TrackNetwork.BearingOf((dx / length, dz / length)), way.Kind));
                        }

                        last = side;
                    }
                }
            }
        }

        _roadSpots[tile] = (_network.Version, spots);
        return spots;
    }

    /// The rings to show: where roads cross track within SpotReach of the camera, but where a crossing already is.
    private IEnumerable<RoadSpot> SpotsShown(TerrainSource source)
    {
        var camera = ToRoute(source, _camera.X, _camera.Z);
        var crossings = _network.Objects.Values.Where(o => o.Kind == ObjectKind.Crossing).ToList();
        foreach (var (tile, segments) in _network.TileSegments)
        {
            var (cx, cz) = ((tile.I + 0.5) * Tiles.Size, -(tile.J + 0.5) * Tiles.Size);
            if (Math.Max(Math.Abs(cx - camera.X), Math.Abs(cz - camera.Z)) > SpotReach + Tiles.Size * 0.5 || segments.Count == 0)
                continue;
            foreach (var spot in SpotsOf(tile, segments))
                if (!crossings.Any(c => Math.Abs(c.X - spot.X) < SpotHidden && Math.Abs(c.Z - spot.Z) < SpotHidden))
                    yield return spot;
        }
    }

    /// A crossing put down, as one change, selected.
    private void PlaceCrossing(TerrainSource source, (double X, double Z) at, double heading, double width)
    {
        BeginChange();
        _selectedObject = _network.PlaceObject(new RouteObject
        {
            Kind = ObjectKind.Crossing, Model = "crossing", X = at.X, Y = HeightAt(source)(at.X, at.Z), Z = at.Z, Heading = heading % 360.0,
            Width = width, Approach = _crossingApproach, Surface = _crossingSurface, Warning = _crossingWarning,
        });
        EndChange();
    }

    /// The crossing whose ring is under the pointer, if one's within reach on screen.
    private RouteObject? CrossingUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size) =>
        _network.Objects.Values.Where(o => o.Kind == ObjectKind.Crossing)
            .Select(o => (Crossing: o, At: Project(Ground(source, (o.X, o.Z)), origin, size)))
            .Where(c => c.At is { } at && Distance(at, mouse) < S(SpotPixels))
            .OrderBy(c => Distance(c.At!.Value, mouse)).Select(c => c.Crossing).FirstOrDefault();

    private static float Distance(float2 a, float2 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// Once a frame in 3D with the Roads tool: placing, a click on a ring puts a crossing there, a press on the track and a drag one
    /// where it was pressed; editing, a click selects a crossing, Delete or Backspace takes it away.
    private void RoadsInput(bool over)
    {
        (_spotHovered, _crossingGhost) = (null, null);
        if (!OnRoads || !_world3D || _terrain is not { } terrain)
        {
            _crossingDrag = null;
            return;
        }

        var source = terrain.Source;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        if (!_roadsPlace)
        {
            _crossingDrag = null;
            if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
                && CrossingKept() && _selectedObject is { } doomed)
            {
                BeginChange();
                _network.DeleteObject(doomed);
                EndChange();
                _selectedObject = null;
            }

            if (over && !_looking && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                ClearSelection();
                _selectedObject = CrossingUnderPointer(mouse, source, origin, size);
            }

            return;
        }

        // (A drag let go puts its crossing down, wherever the pointer's gone.)
        if (_crossingDrag is { } drag && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _crossingDrag = null;
            var heading = TrackNetwork.BearingOf(JunctionGeometry.LeftOf(drag.Way));
            if (_pointerGround is { } let)
            {
                var p = ToRoute(source, let.X, let.Z);
                var (dx, dz) = (p.X - drag.At.X, p.Z - drag.At.Z);
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length >= DragLeast)
                    heading = TrackNetwork.BearingOf((dx / length, dz / length));
            }

            PlaceCrossing(source, drag.At, heading, HandWidth);
            return;
        }

        if (!over || _looking || _crossingDrag is not null)
            return;
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        _spotHovered = SpotsShown(source).Select(s => (Spot: s, At: Project(Ground(source, (s.X, s.Z)), origin, size)))
            .Where(s => s.At is { } at && Distance(at, mouse) < S(SpotPixels)).OrderBy(s => Distance(s.At!.Value, mouse)).Select(s => s.Spot).FirstOrDefault();
        if (_spotHovered is { } spot)
        {
            if (clicked)
                PlaceCrossing(source, (spot.X, spot.Z), spot.Heading, Crossings.WidthOf(spot.Kind));
            return;
        }

        if (_pointerGround is not { } ground)
            return;
        var at = ToRoute(source, ground.X, ground.Z);
        var reach = S(LinesidePickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / size.Y;
        if (_visibleSegments.Where(s => s.Part.DistanceTo(at) < reach).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(at);
        _crossingGhost = (segment.Part.At(t), segment.Part.DirectionAt(t));
        if (clicked)
            _crossingDrag = _crossingGhost;
    }

    // --- Drawn over the world. ---

    /// The rings where roads cross the track (lit under the pointer), each crossing's (the one selected in white), and, placing, where
    /// one would go on the track and the way a drag would run its road.
    private void DrawCrossings(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Ring((double X, double Z) at, Rgba color, bool filled)
        {
            if (Project(Ground(source, at), origin, size) is not { } p)
                return;
            draw.AddCircle(p, S(9f), Rgba.Hex(0x101114, 0.6f), 0, S(4f));
            draw.AddCircle(p, S(9f), color, 0, S(2f));
            if (filled)
                draw.AddCircleFilled(p, S(3.5f), color);
        }

        if (_roadsPlace)
            foreach (var spot in SpotsShown(source))
                Ring((spot.X, spot.Z), ReferenceEquals(spot, _spotHovered) ? Rgba.White : Accent, false);
        var selected = CrossingKept() ? _selectedObject : null;
        foreach (var o in _network.Objects.Values)
            if (o.Kind == ObjectKind.Crossing)
                Ring((o.X, o.Z), ReferenceEquals(o, selected) ? Rgba.White : Rgba.Hex(0xD8DADF), true);

        if (_crossingDrag is { } drag)
        {
            Ring(drag.At, Rgba.White, true);
            if (_pointerGround is { } ground && Project(Ground(source, drag.At), origin, size) is { } from
                && Project(Ground(source, ToRoute(source, ground.X, ground.Z)), origin, size) is { } to)
                draw.AddLine(from, to, Rgba.White.WithAlpha(0.8f), S(2f));
        }
        else if (_crossingGhost is { } ghost)
            Ring(ghost.At, Rgba.White.WithAlpha(0.7f), false);
    }

    /// Roads: a road running away into the distance, its edges closing in, its middle dashed.
    private static void RoadsIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var line = S(1.5f);
        list.AddLine(new float2(min.X + w * 0.38f, min.Y), new float2(min.X, max.Y), color, line);
        list.AddLine(new float2(max.X - w * 0.38f, min.Y), new float2(max.X, max.Y), color, line);
        var cx = min.X + w * 0.5f;
        list.AddLine(new float2(cx, min.Y + h * 0.04f), new float2(cx, min.Y + h * 0.22f), color, line);
        list.AddLine(new float2(cx, min.Y + h * 0.4f), new float2(cx, min.Y + h * 0.62f), color, line);
        list.AddLine(new float2(cx, min.Y + h * 0.8f), new float2(cx, max.Y), color, line);
    }
}
