using Brutal.ImGuiApi;
using Highball.Sim;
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
/// surface, its masts' and cantilever's parts, whether it's an island and how far its road runs on as the window has them (a crossing
/// kept to put down: the window's settings).
///
/// Editing: a click on a crossing's ring selects it; the window changes it (each change one to undo), Delete or Backspace takes it
/// away. A selected crossing's masts and cantilevers each have a ring at their foot: a click on one picks it, and its gizmo's arrows
/// (along the road, across it) move it, let go one change to undo; the window puts it back where it stands of itself. Its track
/// circuits' starts (Sim's CrossingCircuits: where each approach begins, out along each track and branch) each have a ring on the
/// track, hollow where it stands of itself: a press on one picks it and drags it along the track, let go one change to undo (every
/// start then set where it is); the window adds one (a click on the track), takes the picked one away (Delete too: its branch's
/// start goes back to where it stands of itself), or puts them all back.
///
/// The crossings are laid out again from the track whenever the network changes (RouteWorld.CrossingLayouts), drawn (CrossingMeshes)
/// and their roads given to the trackbed to shape the ground under (Trackbed.Road).
public sealed partial class EditorScreen
{
    /// Whether the Roads tool places crossings (or edits those there); a new one as the window has it (its surface, its masts' and
    /// cantilever's parts, whether it's an island), and how far its road runs on past the tracks (metres).
    private bool _roadsPlace = true;
    private RouteObject _crossingKind = new()
    {
        Kind = ObjectKind.Crossing, Model = "crossing", Surface = Crossings.Surfaces[0], MastCrossbuck = true, MastGate = true, Flashers = "Facing",
        CantileverCrossbuck = true, PoleFlashers = "Both", ArmFlashers = "Both", House = "house_case",
    };
    private float _crossingApproach = (float)Crossings.DefaultApproach;

    /// A selected crossing's road width, approach and heading as their sliders are being dragged (put in when they're let go).
    private float _crossingApproachEdit, _crossingHeadingEdit;

    /// Where an OpenStreetMap road crosses laid track: the place, the way the road runs (bearing), its kind (the Tiles window's).
    private sealed record RoadSpot(double X, double Z, double Heading, TileWay Way);

    /// Each tile's OpenStreetMap roads (read once), and the places they cross its track (worked out again when the track changes).
    private readonly Dictionary<Tile, List<TileWay>> _roadWays = [];

    /// Each tile's OpenStreetMap railways (read once, for the Inspector).
    private readonly Dictionary<Tile, List<TileWay>> _railWays = [];
    private readonly Dictionary<Tile, (int Version, List<RoadSpot> Spots)> _roadSpots = [];

    /// The terrain's held tiles' version when the road caches were last let go of what's gone.
    private int _roadCachesOf = -1;

    /// Once the terrain's held tiles have changed: the OpenStreetMap roads and the rings where they cross track of tiles no longer held
    /// let go, as the tiles are.
    private void PruneRoadCaches(TerrainSource source)
    {
        if (_roadCachesOf == source.TilesVersion)
            return;
        _roadCachesOf = source.TilesVersion;
        bool Gone(Tile tile) => !source.TilesHeld.ContainsKey(new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J));
        foreach (var tile in _roadWays.Keys.Where(Gone).ToList())
            _roadWays.Remove(tile);
        foreach (var tile in _railWays.Keys.Where(Gone).ToList())
            _railWays.Remove(tile);
        foreach (var tile in _roadSpots.Keys.Where(Gone).ToList())
            _roadSpots.Remove(tile);
    }

    /// The ring under the pointer, if one is; the place on the track under it (and the way the track runs there), if it's near one;
    /// where a drag started on the track, if one has.
    private RoadSpot? _spotHovered;
    private ((double X, double Z) At, (double X, double Z) Way)? _crossingGhost, _crossingDrag;

    /// The selected crossing's mast or cantilever picked (Crossings.DeviceOf; -1, none); its gizmo's arrow being dragged, the crossing
    /// as it was and as it's being dragged to, and where on the arrow it was taken.
    private int _crossingDevice = -1;
    private enum DeviceHandle { None, Along, Across }
    private DeviceHandle _deviceHandle;
    private RouteObject? _deviceFrom, _deviceTo;
    private double _deviceGrab;

    /// The selected crossing's circuit start picked (its place among CrossingCircuits.EndsOf's; -1, none), the crossing as it was and as
    /// it's being dragged to while it's dragged, and whether a click on the track adds one.
    private int _circuitPicked = -1;
    private RouteObject? _circuitFrom, _circuitTo;
    private bool _addingCircuit;

    /// How far from the pointer's place on the ground a circuit start finds its track (metres).
    private const double CircuitSnap = 12.0;

    /// How far from the camera rings are looked for (metres); how near the pointer has to be to one on screen (pixels); how near an
    /// existing crossing hides one (metres); how far a press has to be dragged to set the road's way (metres).
    private const double SpotReach = 3000.0, SpotHidden = 15.0, DragLeast = 2.0;
    private const float SpotPixels = 14f;

    private bool OnRoads => _tool == Tool.Roads;

    /// Whether an object's a crossing that's still there as it was.
    private bool CrossingKept() => ObjectKept() && _selectedObject is { Kind: ObjectKind.Crossing };

    // --- The window. ---

    /// Turns the Roads tool to a page (from its buttons or the Roads menu), letting go of a road or a surface half made.
    private void SetRoadsPage(RoadsPage page)
    {
        if (_roadsPage == page)
            return;
        _roadsPage = page;
        ClearRoad();
        _surfaceCorners.Clear();
    }

    /// The Roads window: Crossings, Place or Edit; placing, a new crossing's parts (CrossingParts) and its road's approach; editing,
    /// the selected one's parts, its picked mast's or cantilever's position, its road's width, approach and the way it runs.
    private void DrawRoadsWindow()
    {
        // (Editing's done on what's selected, in the Inspector: a band only to lay or place. Road, Surface and Crossing are the toolbar's
        // and the menu's.)
        var placing = _roadsPage switch { RoadsPage.Roads => _roadLay, RoadsPage.Surfaces => _surfaceLay, _ => _roadsPlace };
        if (!placing)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Roads", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        switch (_roadsPage)
        {
            case RoadsPage.Roads:
                DrawRoadsPage(width);
                break;
            case RoadsPage.Surfaces:
                DrawSurfacesPage(width);
                break;
            default:
                CrossingParts(_crossingKind, width, "place", changed => _crossingKind = changed, []);
                if (!_crossingKind.Island)
                {
                    Section("Placement");
                    Slider("##crossingapproach", "Past the tracks", ref _crossingApproach, (float)Crossings.MinApproach, (float)Crossings.MaxApproach, width, "",
                        true, v => Units.Length(v));
                }

                break;
        }

        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// How wide a row's buttons are and how many go on a row: all on one if every name fits its share of the width, else as many as fit
    /// the widest name, the rest on rows under them, each as wide.
    private static (float2 Each, int PerRow) SegmentFit(string[] names, float width)
    {
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var widest = names.Length == 0 ? 0f : names.Max(n => ImGui.CalcTextSize(n).X) + ImGui.GetStyle().FramePadding.X * 2f;
        var perRow = Math.Clamp((int)((width + gap) / (widest + gap)), 1, Math.Max(names.Length, 1));
        // (Rows as even as they can be: five that fit three a row go three and two, not as three and two lopsided by more.)
        var rows = (names.Length + perRow - 1) / perRow;
        perRow = Math.Max(1, (names.Length + rows - 1) / rows);
        return (new float2((width - gap * (perRow - 1)) / perRow, 0f), perRow);
    }

    /// A choice of a few, a row of buttons under a heading; whether it changed.
    private static bool Choice(string title, string id, string[] options, ref string picked, float width)
    {
        Section(title);
        var (each, perRow) = SegmentFit(options, width);
        var changed = false;
        for (var k = 0; k < options.Length; k++)
        {
            if (k % perRow != 0)
                ImGui.SameLine();
            if (Segment($"{options[k]}{id}", picked == options[k], each, Accent) && picked != options[k])
                (picked, changed) = (options[k], true);
        }

        return changed;
    }

    /// A row of buttons, one of a few kinds (each as saved, and its name), under a small label; whether it changed.
    private static bool KindRow<T>(string label, string id, (T Kind, string Name)[] options, ref T picked, float width)
    {
        ImGui.TextColored(TextDim.Float4, label);
        var (each, perRow) = SegmentFit([.. options.Select(o => o.Name)], width);
        var changed = false;
        for (var k = 0; k < options.Length; k++)
        {
            if (k % perRow != 0)
                ImGui.SameLine();
            if (Segment($"{options[k].Name}{id}", Equals(picked, options[k].Kind), each, Accent) && !Equals(picked, options[k].Kind))
                (picked, changed) = (options[k].Kind, true);
        }

        return changed;
    }

    /// A row of parts, each a button lit while it's there and a click putting it on or off; the parts' states as they are after.
    private static bool[] PartRow(string id, string[] names, bool[] on, float width)
    {
        var (each, perRow) = SegmentFit(names, width);
        var after = (bool[])on.Clone();
        for (var k = 0; k < names.Length; k++)
        {
            if (k % perRow != 0)
                ImGui.SameLine();
            if (Segment($"{names[k]}##{id}{k}", on[k], each, Accent))
                after[k] = !on[k];
        }

        return after;
    }

    /// One of a crossing's tracks as the window names it: its number, and, the first's and the last's, which side of the others it's on.
    private static string TrackName(CrossingTrack[] tracks, int k)
    {
        var (first, last) = (tracks[0].At, tracks[^1].At);
        var way = k == 0 ? (X: first.X - last.X, Z: first.Z - last.Z) : (X: last.X - first.X, Z: last.Z - first.Z);
        // (z runs south.)
        var side = Math.Abs(way.X) > Math.Abs(way.Z) ? way.X > 0.0 ? "east" : "west" : way.Z > 0.0 ? "south" : "north";
        return k == 0 || k == tracks.Length - 1 ? $"track {k + 1} ({side})" : $"track {k + 1}";
    }

    /// A crossing's parts as the window has them, each change handed on as the crossing changed: its surface; its masts' crossbuck and
    /// gate, which way their flashers face, their side; whether it has a cantilever, its crossbuck, which way its pole's and its arm's
    /// flashers face; whether it's only its surface over the tracks.
    /// tracks: those it crosses, in order along its road (none for one not placed yet).
    private void CrossingParts(RouteObject c, float width, string id, Action<RouteObject> changed, CrossingTrack[] tracks)
    {
        if (!_form)
            Section("Road");
        var names = RoadSection.Crossable.Select(t => RoadSection.Of(t).Name).ToArray();
        string? preset = RoadSection.Of(c.Preset).Name;
        ModelList("Preset", $"##{id}preset", names, ref preset, width);
        var picked = RoadSection.Crossable[Math.Max(0, Array.IndexOf(names, preset))];
        if (picked != c.Preset)
            changed(c with { Preset = picked });
        var road = c.RoadSurface is "" ? Crossings.Roads[0].Name : c.RoadSurface;
        if (Choice("Surface", $"##{id}road", Crossings.RoadSurfaces, ref road, width))
            changed(c with { RoadSurface = road });
        var condition = (RoadCondition)Crossings.WearOf(c);
        if (Crossings.ShowsWear(c.Preset, road) && KindRow("Condition", $"##{id}condition", Conditions, ref condition, width))
            changed(c with { Condition = condition });
        var island = c.Island;
        Toggle($"##{id}island", "Island only (no road)", ref island, width);
        if (island != c.Island)
            changed(c with { Island = island });

        // (All its tracks' panels at once; and, where it crosses more than one, each track's own.)
        var pads = Enumerable.Range(0, Math.Max(tracks.Length, 1)).Select(k => Crossings.PadOf(c, k)).ToArray();
        var surface = pads.All(p => p == pads[0]) ? pads[0] : "";
        if (Choice(tracks.Length > 1 ? "Panels, all tracks" : "Panels", $"##{id}surface", Crossings.Surfaces, ref surface, width))
            changed(c with { Surface = surface, Pads = [] });
        for (var k = 0; k < tracks.Length && tracks.Length > 1; k++)
        {
            var pad = pads[k];
            if (!Choice($"Panels, {TrackName(tracks, k)}", $"##{id}pad{k}", Crossings.Surfaces, ref pad, width))
                continue;
            var after = (string[])pads.Clone();
            after[k] = pad;
            changed(c with { Pads = after });
        }

        Section("Mast");
        bool[] mast = [c.MastCrossbuck, c.MastGate];
        var mastAfter = PartRow($"{id}mast", ["Crossbuck", "Gate"], mast, width);
        if (!mastAfter.SequenceEqual(mast))
            changed(c with { MastCrossbuck = mastAfter[0], MastGate = mastAfter[1] });
        var flashers = c.Flashers is "" ? "None" : c.Flashers;
        if (KindRow("Flashers", $"##{id}flashers", Crossings.FacingKinds, ref flashers, width))
            changed(c with { Flashers = flashers });
        var swap = c.Swap;
        Toggle($"##{id}swap", "On the left of the traffic", ref swap, width);
        if (swap != c.Swap)
            changed(c with { Swap = swap });

        Section("Cantilever");
        var on = c.Cantilever;
        Toggle($"##{id}cantilever", "Over the road", ref on, width);
        if (on != c.Cantilever)
            changed(c with { Cantilever = on });
        if (c.Cantilever)
        {
            bool[] crossbuck = [c.CantileverCrossbuck];
            if (PartRow($"{id}cantilevercrossbuck", ["Crossbuck"], crossbuck, width)[0] != c.CantileverCrossbuck)
                changed(c with { CantileverCrossbuck = !c.CantileverCrossbuck });
            var arm = c.ArmFlashers is "" ? "None" : c.ArmFlashers;
            if (KindRow("Arm flashers", $"##{id}arm", Crossings.FacingKinds, ref arm, width))
                changed(c with { ArmFlashers = arm });
            var pole = c.PoleFlashers is "" ? "None" : c.PoleFlashers;
            if (KindRow("Pole flashers", $"##{id}pole", Crossings.FacingKinds, ref pole, width))
                changed(c with { PoleFlashers = pole });
        }

        Section("House");
        var house = c.House;
        if (KindRow("Kind", $"##{id}house", Crossings.HouseKinds, ref house, width))
            changed(c with { House = house });
    }

    /// The selected crossing's settings, each change put in as one change to undo (a slider's when it's let go).
    private void CrossingSettings(RouteObject crossing, float width)
    {
        CrossingParts(crossing, width, "selected", changed => ChangeCrossing(crossing, changed),
            _world.Terrain is { } terrain && LayoutOf(crossing, terrain.Source) is { } layout ? layout.Tracks : []);
        if (_crossingDevice == Crossings.HouseDevice && crossing.House.Length == 0)
            _crossingDevice = -1;

        Section("Track circuits");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Add start##circuitadd", _addingCircuit, half, Accent))
            _addingCircuit = !_addingCircuit;
        ImGui.SameLine();
        ImGui.BeginDisabled(crossing.Circuits.Length == 0);
        if (Segment("Reset##circuitreset", false, half, Accent))
        {
            ChangeCrossing(crossing, crossing with { Circuits = [] });
            _circuitPicked = -1;
        }
        ImGui.EndDisabled();
        if (_circuitPicked >= 0 && Segment("Remove start##circuitremove", false, new float2(width, 0f), Accent))
            RemoveCircuitStart(crossing);

        if (_crossingDevice >= 0)
        {
            Section(_crossingDevice == Crossings.HouseDevice ? "House" : _crossingDevice % 2 == 1 ? "Cantilever" : "Mast");
            var moved = crossing.Moves.Length >= _crossingDevice * 2 + 2
                        && (crossing.Moves[_crossingDevice * 2] != 0.0 || crossing.Moves[_crossingDevice * 2 + 1] != 0.0);
            ImGui.BeginDisabled(!moved);
            if (Segment("Reset position##crossingdevice", false, new float2(width, 0f), Accent))
                ChangeCrossing(crossing, crossing with { Moves = Crossings.Moved(crossing.Moves, _crossingDevice, 0.0, 0.0) });
            ImGui.EndDisabled();
        }

        if (!ImGui.IsAnyItemActive())
            (_crossingApproachEdit, _crossingHeadingEdit) = ((float)crossing.Approach, (float)(crossing.Heading % 180.0));
        Section("Placement");
        if (!crossing.Island)
        {
            Slider("##crossingapproachedit", "Past the tracks", ref _crossingApproachEdit, (float)Crossings.MinApproach, (float)Crossings.MaxApproach, width, "", true,
                v => Units.Length(v));
            if (ImGui.IsItemDeactivated())
                ChangeCrossing(crossing, crossing with { Approach = _crossingApproachEdit });
            ImGui.Dummy(new float2(0f, S(2f)));
        }
        Slider("##crossingheading", "Heading", ref _crossingHeadingEdit, 0f, 180f, width, "0°");
        if (ImGui.IsItemDeactivated())
        {
            // (Turned about, its road comes to its tracks the other way round.)
            var turned = Math.Cos((_crossingHeadingEdit - crossing.Heading) * Math.PI / 180.0) < 0.0;
            ChangeCrossing(crossing, crossing with { Heading = _crossingHeadingEdit, Pads = turned ? [.. crossing.Pads.Reverse()] : crossing.Pads });
        }
    }

    /// A crossing changed, as one change to undo, the roads at its ends following it (FollowCrossing); it stays selected.
    private void ChangeCrossing(RouteObject was, RouteObject now)
    {
        var before = _world.Terrain is { } laid ? _world.CrossingLayouts(laid.Source).FirstOrDefault(l => l.Crossing.Id == was.Id) : null;
        BeginChange();
        _world.Track.Replace(was, now);
        if (_world.Terrain is { } terrain && before is not null && _world.LayCrossing(now, terrain.Source).Layout is { } after)
            FollowCrossing(terrain.Source, before, after);
        EndChange();
        _selectedObject = now;
    }

    // --- Placing and picking. ---

    /// The OpenStreetMap roads of a tile, read the first time they're wanted (none if it has no Roads.bin).
    private List<TileWay> RoadWaysOf(Tile tile) => WaysOf(_roadWays, tile, "Roads.bin");

    /// The OpenStreetMap railways of a tile, read the first time they're wanted (none if it has no Track.bin).
    private List<TileWay> RailWaysOf(Tile tile) => WaysOf(_railWays, tile, "Track.bin");

    private static List<TileWay> WaysOf(Dictionary<Tile, List<TileWay>> read, Tile tile, string name)
    {
        if (read.TryGetValue(tile, out var known))
            return known;
        var path = Path.Combine(TileFiles.FolderOf(tile), name);
        List<TileWay> ways = [];
        try
        {
            if (File.Exists(path))
                ways = TileFiles.ReadWays(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            RailWerkz.Core.Logging.Log.Warn($"{name}: {TileFiles.NameOf(tile)}: {e.Message}");
        }

        return read[tile] = ways;
    }

    /// Where a tile's roads cross its track (again once the track's changed): each piece of a road between two of its points walked
    /// along in steps, a crossing where it changes sides of a segment near it, found exactly between.
    private List<RoadSpot> SpotsOf(Tile tile, HashSet<TrackSegment> segments)
    {
        if (_roadSpots.TryGetValue(tile, out var known) && known.Version == _world.Track.Version)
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
                foreach (var u in TrackCrossings(v => (a.X + dx * v, a.Z + dz * v), length, segments))
                {
                    var at = (X: a.X + dx * u, Z: a.Z + dz * u);
                    if (!spots.Any(o => Math.Abs(o.X - at.X) + Math.Abs(o.Z - at.Z) < 3.0))
                        spots.Add(new RoadSpot(at.X, at.Z, TrackNetwork.BearingOf((dx / length, dz / length)), way));
                }
            }
        }

        _roadSpots[tile] = (_world.Track.Version, spots);
        return spots;
    }

    /// Where a line (at: a place a share of the way along it, so long) crosses any of the segments given: walked along in steps of 2 m, a
    /// crossing wherever it changes sides of one within 4 m of it, found exactly between (bisected), each as its share of the way along.
    private static List<double> TrackCrossings(Func<double, (double X, double Z)> at, double length, IEnumerable<TrackSegment> segments)
    {
        var found = new List<double>();
        var steps = Math.Max(1, (int)Math.Ceiling(length / 2.0));
        foreach (var segment in segments)
        {
            var part = segment.Part;
            double Side(double u, out double distance)
            {
                var q = at(u);
                var t = part.NearestShare(q);
                var foot = part.At(t);
                distance = Math.Sqrt((q.X - foot.X) * (q.X - foot.X) + (q.Z - foot.Z) * (q.Z - foot.Z));
                var left = JunctionGeometry.LeftOf(part.DirectionAt(t));
                return (q.X - foot.X) * left.X + (q.Z - foot.Z) * left.Z;
            }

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

                    var crossed = (lo + hi) * 0.5;
                    Side(crossed, out var off);
                    if (off < 0.3)
                        found.Add(crossed);
                }

                last = side;
            }
        }

        return found;
    }

    /// The rings to show: where roads cross track within SpotReach of the camera, but where a crossing already is.
    private IEnumerable<RoadSpot> SpotsShown(TerrainSource source)
    {
        var camera = source.ToRoute(_camera.X, _camera.Z);
        foreach (var (tile, segments) in _world.Track.TileSegments)
        {
            var (cx, cz) = ((tile.I + 0.5) * Tiles.Size, -(tile.J + 0.5) * Tiles.Size);
            if (Math.Max(Math.Abs(cx - camera.X), Math.Abs(cz - camera.Z)) > SpotReach + Tiles.Size * 0.5 || segments.Count == 0)
                continue;
            foreach (var spot in SpotsOf(tile, segments))
                if (!_world.Track.ObjectsAround(Tiles.Under((spot.X, spot.Z)))
                        .Any(c => c.Kind == ObjectKind.Crossing && Math.Abs(c.X - spot.X) < SpotHidden && Math.Abs(c.Z - spot.Z) < SpotHidden))
                    yield return spot;
        }
    }

    /// A crossing put down, as one change, selected.
    private void PlaceCrossing(TerrainSource source, (double X, double Z) at, double heading, RoadType preset, string surface, RoadCondition condition)
    {
        BeginChange();
        _selectedObject = _world.Track.PlaceObject(NewCrossing(source, at, heading, preset, surface, _crossingApproach, condition));
        EndChange();
    }

    /// A crossing as the Crossings page would place it (its parts as set there), at a place, its road running a way (a bearing), of a
    /// preset and surface, so far past the tracks.
    private RouteObject NewCrossing(TerrainSource source, (double X, double Z) at, double heading, RoadType preset, string surface, double approach, RoadCondition condition) => new()
    {
        Kind = ObjectKind.Crossing, Model = "crossing", X = at.X, Y = HeightAt(source)(at.X, at.Z), Z = at.Z, Heading = heading % 360.0,
        Preset = preset, Approach = approach, Island = _crossingKind.Island, RoadSurface = surface, Condition = condition,
        Surface = _crossingKind.Surface,
        MastCrossbuck = _crossingKind.MastCrossbuck, MastGate = _crossingKind.MastGate, Flashers = _crossingKind.Flashers,
        Cantilever = _crossingKind.Cantilever, CantileverCrossbuck = _crossingKind.CantileverCrossbuck, PoleFlashers = _crossingKind.PoleFlashers,
        ArmFlashers = _crossingKind.ArmFlashers, Swap = _crossingKind.Swap, House = _crossingKind.House,
    };

    /// The crossing whose ring is under the pointer, if one's within reach on screen.
    private RouteObject? CrossingUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size) =>
        _visibleObjects.Where(o => o.Kind == ObjectKind.Crossing)
            .Select(o => (Crossing: o, At: Project(Ground(source, (o.X, o.Z)), origin, size)))
            .Where(c => c.At is { } at && Distance(at, mouse) < S(SpotPixels))
            .OrderBy(c => Distance(c.At!.Value, mouse)).Select(c => c.Crossing).FirstOrDefault();

    private static float Distance(float2 a, float2 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// Once a frame in 3D with the Roads tool: placing, a click on a ring puts a crossing there, a press on the track and a drag one
    /// where it was pressed; editing, a click selects a crossing, Delete or Backspace takes it away.
    private void RoadsInput(bool over)
    {
        (_spotHovered, _crossingGhost) = (null, null);
        if (!OnRoads || !_world3D || _world.Terrain is not { } terrain)
        {
            _crossingDrag = null;
            return;
        }

        var source = terrain.Source;
        if (OnRoadsPage)
        {
            RoadToolInput(over, source);
            return;
        }

        if (OnSurfacesPage)
        {
            SurfaceInput(over, source);
            return;
        }

        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        if (!_roadsPlace)
        {
            _crossingDrag = null;
            if (!CrossingKept())
                _crossingDevice = -1;
            if (!CrossingKept())
                (_circuitPicked, _addingCircuit, _circuitFrom, _circuitTo) = (-1, false, null, null);
            if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
                && CrossingKept() && _selectedObject is { } doomed)
            {
                if (_circuitPicked >= 0)
                    RemoveCircuitStart(doomed);
                else
                {
                    BeginChange();
                    _world.Track.DeleteObject(doomed);
                    EndChange();
                    (_selectedObject, _crossingDevice) = (null, -1);
                }

                Sfx.Back();
            }

            if (CrossingKept() && _selectedObject is { } circuited && (_circuitFrom is not null || over && !_fly.Looking)
                && CircuitInput(circuited, mouse, source, origin, size))
                return;
            if ((_deviceHandle != DeviceHandle.None || over && !_fly.Looking) && DeviceGizmoInput(mouse, source, origin, size))
                return;
            if (over && !_fly.Looking && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                // (A ring of the selected crossing's masts or cantilevers picks it; else a crossing's ring selects it.)
                if (CrossingKept() && _selectedObject is { } selected && DeviceUnderPointer(selected, mouse, source, origin, size) is { } device)
                {
                    (_crossingDevice, _circuitPicked) = (device, -1);
                    return;
                }

                ClearSelection();
                _selectedObject = CrossingUnderPointer(mouse, source, origin, size);
                (_crossingDevice, _circuitPicked, _addingCircuit) = (-1, -1, false);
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
                var p = source.ToRoute(let.X, let.Z);
                var (dx, dz) = (p.X - drag.At.X, p.Z - drag.At.Z);
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length >= DragLeast)
                    heading = TrackNetwork.BearingOf((dx / length, dz / length));
            }

            PlaceCrossing(source, drag.At, heading, _crossingKind.Preset, _crossingKind.RoadSurface, _crossingKind.Condition);
            return;
        }

        if (!over || _fly.Looking || _crossingDrag is not null)
            return;
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        _spotHovered = SpotsShown(source).Select(s => (Spot: s, At: Project(Ground(source, (s.X, s.Z)), origin, size)))
            .Where(s => s.At is { } at && Distance(at, mouse) < S(SpotPixels)).OrderBy(s => Distance(s.At!.Value, mouse)).Select(s => s.Spot).FirstOrDefault();
        if (_spotHovered is { } spot)
        {
            // (On a laid road, as it's laid (its preset and surface, along it); else as the OpenStreetMap road's kind has it.)
            if (clicked)
            {
                if (LaidRoadAt((spot.X, spot.Z)) is ({ } laid, var along))
                    PlaceCrossing(source, (spot.X, spot.Z), TrackNetwork.BearingOf(laid.Part.DirectionAt(along)), RoadSection.CrossableFor(laid.Type), laid.Surface, laid.Edges.Condition);
                else
                    PlaceCrossing(source, (spot.X, spot.Z), spot.Heading, RoadSection.CrossableFor(RoadSection.FromOsm(spot.Way)), _crossingKind.RoadSurface, _crossingKind.Condition);
            }

            return;
        }

        if (_pointerGround is not { } ground)
            return;
        var at = source.ToRoute(ground.X, ground.Z);
        var reach = S(LinesidePickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / size.Y;
        if (_visibleSegments.Where(s => s.Part.DistanceTo(at) < reach).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(at);
        _crossingGhost = (segment.Part.At(t), segment.Part.DirectionAt(t));
        if (clicked)
            _crossingDrag = _crossingGhost;
    }

    // --- Drawn over the world. ---

    /// The rings (RingDot) where roads cross the track (lit under the pointer), each crossing's (the one selected white), the selected
    /// crossing's masts' and cantilevers' (the one picked white, with its gizmo), and, placing, where one would go on the track and the
    /// way a drag would run its road.
    private void DrawCrossings(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        void Ring((double X, double Z) at, bool picked, bool filled)
        {
            if (Project(Ground(source, at), origin, size) is { } p)
                RingDot(draw, p, picked, filled);
        }

        if (_roadsPlace)
            foreach (var spot in SpotsShown(source))
                Ring((spot.X, spot.Z), false, ReferenceEquals(spot, _spotHovered));
        var selected = CrossingKept() ? _selectedObject : null;
        foreach (var o in _visibleObjects)
            if (o.Kind == ObjectKind.Crossing)
                Ring((o.X, o.Z), ReferenceEquals(o, selected), true);

        if (!_roadsPlace && selected is not null)
        {
            var crossing = _deviceTo ?? selected;
            foreach (var (device, at) in DevicesOf(crossing, source))
                Ring(at, device == _crossingDevice, true);
            DrawDeviceGizmo(draw, crossing, source, origin, size);
            var ends = Circuits.EndsOf(_circuitTo ?? selected);
            for (var k = 0; k < ends.Count; k++)
                Ring((ends[k].X, ends[k].Z), k == _circuitPicked, ends[k].Set);
            if (_addingCircuit && _pointerGround is { } pointed && OnTrack(source.ToRoute(pointed.X, pointed.Z)) is { } ghost)
                Ring(ghost, true, false);
        }

        if (_crossingDrag is { } drag)
        {
            Ring(drag.At, true, true);
            if (_pointerGround is { } ground && Project(Ground(source, drag.At), origin, size) is { } from
                && Project(Ground(source, source.ToRoute(ground.X, ground.Z)), origin, size) is { } to)
                draw.AddLine(from, to, Rgba.White.WithAlpha(0.8f), S(2f));
        }
        else if (_crossingGhost is { } ghost)
            Ring(ghost.At, true, false);
    }

    // --- Its track circuits. ---

    /// Where crossings' circuits lie on the track as it's laid here (Sim's own, on a railway of the editor's track).
    private CrossingCircuits Circuits
    {
        get
        {
            if (_circuits is null || !ReferenceEquals(_circuitsTrack, _world.Track))
                (_circuits, _circuitsTrack) = (new CrossingCircuits(new Railway(_world.Track)), _world.Track);
            return _circuits;
        }
    }

    private CrossingCircuits? _circuits;
    private TrackNetwork? _circuitsTrack;

    /// The place on the track nearest a place (the route's metres), within CircuitSnap.
    private (double X, double Z)? OnTrack((double X, double Z) at) =>
        _world.Track.SegmentsNear(at, CircuitSnap).MinBy(s => s.Part.DistanceTo(at)) is { } segment && segment.Part.DistanceTo(at) <= CircuitSnap
            ? segment.Part.At(segment.Part.NearestShare(at)) : null;

    /// Places as a crossing's Circuits have them (x then z of each).
    private static double[] Starts(IEnumerable<(double X, double Z)> places) => [.. places.SelectMany(p => (double[])[p.X, p.Z])];

    /// The start nearest a place among a crossing's, as its circuits lie now.
    private int NearestStart(RouteObject crossing, (double X, double Z) at) =>
        Circuits.EndsOf(crossing).Select((e, k) => (K: k, D: (e.X - at.X) * (e.X - at.X) + (e.Z - at.Z) * (e.Z - at.Z))).DefaultIfEmpty((K: -1, D: 0.0)).MinBy(e => e.D).K;

    /// The picked start taken away, as one change to undo (the rest set where they are; its branch's goes back to where it stands of
    /// itself).
    private void RemoveCircuitStart(RouteObject crossing)
    {
        var ends = Circuits.EndsOf(crossing);
        if (_circuitPicked < 0 || _circuitPicked >= ends.Count)
            return;
        var kept = ends.Where((_, k) => k != _circuitPicked).Select(e => (e.X, e.Z)).ToList();
        ChangeCrossing(crossing, crossing with { Circuits = kept.Count > 0 ? Starts(kept) : [] });
        _circuitPicked = -1;
    }

    /// The selected crossing's circuits' input: a start being dragged carried on (along the track under the pointer; let go, every start
    /// set where it is, as one change to undo); adding, a click on the track puts one there; else a press on a start's ring picks it and
    /// takes it to drag. Whether it had the pointer.
    private bool CircuitInput(RouteObject crossing, float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_circuitFrom is { } start)
        {
            var ends = Circuits.EndsOf(start).Select(e => (e.X, e.Z)).ToList();
            if (Pick(mouse, origin, size, source) is { } ground && OnTrack(source.ToRoute(ground.X, ground.Z)) is { } on && _circuitPicked < ends.Count)
            {
                ends[_circuitPicked] = on;
                _circuitTo = start with { Circuits = Starts(ends) };
            }

            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            var to = _circuitTo;
            (_circuitFrom, _circuitTo) = (null, null);
            if (to is not null && !to.Circuits.SequenceEqual(start.Circuits))
            {
                var at = (to.Circuits[_circuitPicked * 2], to.Circuits[_circuitPicked * 2 + 1]);
                ChangeCrossing(start, to);
                _circuitPicked = NearestStart(to, at);
            }

            return true;
        }

        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        if (_addingCircuit)
        {
            if (Pick(mouse, origin, size, source) is { } ground && OnTrack(source.ToRoute(ground.X, ground.Z)) is { } on)
            {
                var now = crossing with { Circuits = Starts(Circuits.EndsOf(crossing).Select(e => (e.X, e.Z)).Append(on)) };
                ChangeCrossing(crossing, now);
                (_circuitPicked, _addingCircuit) = (NearestStart(now, on), false);
            }

            return true;
        }

        var hit = Circuits.EndsOf(crossing).Select((e, k) => (k, At: Project(Ground(source, (e.X, e.Z)), origin, size)))
            .Where(e => e.At is { } p && Distance(p, mouse) < S(SpotPixels)).OrderBy(e => Distance(e.At!.Value, mouse)).Select(e => (int?)e.k).FirstOrDefault();
        if (hit is not { } picked)
            return false;
        (_circuitPicked, _crossingDevice, _circuitFrom, _circuitTo) = (picked, -1, crossing, crossing);
        return true;
    }

    // --- Its masts and cantilevers. ---

    /// A crossing's layout (as the network has it laid; while one of its devices is being dragged, with the crossing as it's dragged
    /// to: moving a device moves nothing else, so it's not laid again).
    private CrossingLayout? LayoutOf(RouteObject crossing, TerrainSource source)
    {
        return _world.CrossingLayoutOf(crossing, source) is { } known
            ? ReferenceEquals(known.Crossing, crossing) ? known : known with { Crossing = crossing }
            : null;
    }

    /// A crossing's masts, cantilevers and house there are (by its Masts, Cantilever and House), each with where it stands.
    private IEnumerable<(int Device, (double X, double Z) At)> DevicesOf(RouteObject crossing, TerrainSource source)
    {
        if (LayoutOf(crossing, source) is not { } layout)
            yield break;
        for (var device = 0; device < Crossings.Devices; device++)
        {
            var cantilever = device % 2 == 1;
            if (device == Crossings.HouseDevice ? crossing.House.Length == 0 : cantilever ? !crossing.Cantilever : !Crossings.HasMasts(crossing))
                continue;
            var (s, left, _, _) = layout.DeviceAt(device);
            yield return (device, layout.Point(s, left));
        }
    }

    /// The selected crossing's mast or cantilever whose ring is under the pointer, if one is.
    private int? DeviceUnderPointer(RouteObject crossing, float2 mouse, TerrainSource source, float2 origin, float2 size) =>
        DevicesOf(crossing, source).Select(d => (d.Device, At: Project(Ground(source, d.At), origin, size)))
            .Where(d => d.At is { } at && Distance(at, mouse) < S(SpotPixels))
            .OrderBy(d => Distance(d.At!.Value, mouse)).Select(d => (int?)d.Device).FirstOrDefault();

    /// The picked device's gizmo arrows on screen: along the road, across it (from its middle to each tip).
    private (float2 Middle, float2 Along, float2 Across)? DeviceGizmo(RouteObject crossing, TerrainSource source, float2 origin, float2 size)
    {
        if (_crossingDevice < 0 || LayoutOf(crossing, source) is not { } layout)
            return null;
        var (s, left, _, _) = layout.DeviceAt(_crossingDevice);
        return Gizmo(source, layout.Point(s, left), layout.Way, origin, size) is { } g ? (g.Middle, g.Forward, g.Across) : null;
    }

    /// The device gizmo's input: a drag carried on (let go, the crossing changed as one change to undo), or a click on an arrow taking
    /// it. Whether it had the pointer.
    private bool DeviceGizmoInput(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (_deviceHandle != DeviceHandle.None && _deviceFrom is { } start)
        {
            if (Pick(mouse, origin, size, source) is { } ground && LayoutOf(start, source) is { } layout)
            {
                var p = source.ToRoute(ground.X, ground.Z);
                var (dx, dz) = (p.X - start.X, p.Z - start.Z);
                var moves = start.Moves.Length >= _crossingDevice * 2 + 2 ? start.Moves : Crossings.Moved(start.Moves, _crossingDevice, 0.0, 0.0);
                var (along, left) = (moves[_crossingDevice * 2], moves[_crossingDevice * 2 + 1]);
                if (_deviceHandle == DeviceHandle.Along)
                    along += dx * layout.Way.X + dz * layout.Way.Z - _deviceGrab;
                else
                    left += dx * layout.Left.X + dz * layout.Left.Z - _deviceGrab;
                _deviceTo = start with { Moves = Crossings.Moved(start.Moves, _crossingDevice, along, left) };
            }

            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return true;
            var to = _deviceTo;
            (_deviceHandle, _deviceFrom, _deviceTo) = (DeviceHandle.None, null, null);
            if (to is not null && !to.Moves.SequenceEqual(start.Moves))
                ChangeCrossing(start, to);
            return true;
        }

        if (!CrossingKept() || _selectedObject is not { } selected || !ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            || DeviceGizmo(selected, source, origin, size) is not { } gizmo || Pick(mouse, origin, size, source) is not { } grabbed)
            return false;
        var (alongPick, acrossPick) = (DistanceToLine(mouse, gizmo.Middle, gizmo.Along), DistanceToLine(mouse, gizmo.Middle, gizmo.Across));
        if (alongPick > S(GizmoPickPixels) && acrossPick > S(GizmoPickPixels) || LayoutOf(selected, source) is not { } at)
            return false;
        var q = source.ToRoute(grabbed.X, grabbed.Z);
        var (gx, gz) = (q.X - selected.X, q.Z - selected.Z);
        _deviceHandle = alongPick <= acrossPick ? DeviceHandle.Along : DeviceHandle.Across;
        _deviceGrab = _deviceHandle == DeviceHandle.Along ? gx * at.Way.X + gz * at.Way.Z : gx * at.Left.X + gz * at.Left.Z;
        (_deviceFrom, _deviceTo) = (selected, selected);
        return true;
    }

    /// The picked device's gizmo: its arrow along the road (red) and across it (blue), the one under the pointer or being dragged lit.
    private void DrawDeviceGizmo(ImDrawListPtr draw, RouteObject crossing, TerrainSource source, float2 origin, float2 size)
    {
        if (DeviceGizmo(crossing, source, origin, size) is not { } g)
            return;
        var mouse = ImGui.GetIO().MousePos;
        var idle = _deviceHandle == DeviceHandle.None;
        Arrow(draw, g.Middle, g.Along, ForwardColor,
            _deviceHandle == DeviceHandle.Along || idle && DistanceToLine(mouse, g.Middle, g.Along) <= S(GizmoPickPixels));
        Arrow(draw, g.Middle, g.Across, AcrossColor,
            _deviceHandle == DeviceHandle.Across || idle && DistanceToLine(mouse, g.Middle, g.Across) <= S(GizmoPickPixels));
    }
}
