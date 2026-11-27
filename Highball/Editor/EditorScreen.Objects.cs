using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The tools that place objects, laid out as the Track and Signalling windows (Place or Edit across the top, then Mode, then
/// Object): Lights and Utility (poles: telegraph, telecom, distribution) stand by the track, one at a click or a fence of them on
/// along it, so far off it; their models are Content/Meshes/Lineside's (light_…, pole_…). Structures stand anywhere, turned and
/// sized; their models are stand-ins for now.
///
/// Placing shows where they'd go, faint, and a click puts them down (TrackNetwork.Objects), each one change to undo: a light or pole
/// by the track nearest the pointer, on the pointer's side; a fence of them from a click along the track towards the pointer, put
/// down by a second click (Delete or Backspace lets it go); a structure at the pointer, turned and sized. Edit: a click on one selects
/// it, shown in the Inspector; Delete takes it away. Every object on screen is drawn as it'd be placed, the one selected in the accent.
public sealed partial class EditorScreen
{
    /// Lights and utility poles: where they go (Free: anywhere, turned as set; Trackside: by the track, so far off it; Roadside to
    /// come), whether a fence (trackside), the models (light_… and pole_…) and the one picked, how they're turned (free, degrees), how
    /// far off the track's middle they stand and a fence's spacing (metres).
    private enum LinesideAt { Free, Trackside, Roadside }
    private LinesideAt _linesideAt = LinesideAt.Trackside;
    private bool _linesideFence;
    private string[] _linesideModels = [];
    private string? _linesideModel;
    private float _linesideRotation, _linesideOffset = 4.5f, _linesideSpacing = 50f;
    private bool _linesideModelsRead;

    /// Whether a model's a light's (else a pole's).
    private static bool IsLight(string? model) => model?.StartsWith("light_", StringComparison.OrdinalIgnoreCase) ?? false;
    private const string LinesideFolder = "Meshes/Lineside";

    /// Structures: the stand-in models and the one picked, how one's turned (degrees) and sized.
    private static readonly string[] StructureModels = ["Station", "Freight shed"];
    private string? _structureModel = StructureModels[0];
    private float _structureRotation, _structureScale = 1f;

    /// The object selected, if one is; the objects in tiles on screen this frame.
    private RouteObject? _selectedObject;
    private readonly List<RouteObject> _visibleObjects = [];

    /// Whether the object selected is still there as it was.
    private bool ObjectKept() => _selectedObject is { } o && _network.Objects.TryGetValue(o.Id, out var known) && ReferenceEquals(known, o);

    /// Nothing selected, of any kind.
    private void ClearSelection() =>
        (_selected, _selectedRun, _selectedJunction, _selectedCircuit, _selectedJoint, _selectedSignal, _selectedObject) = (null, null, null, null, null, null, null);

    /// An object's model as it's shown.
    private static string ObjectName(RouteObject routeObject) => ModelName(routeObject.Model);

    /// Whether lights and poles are what the Objects tool's on.
    private bool OnLineside => _tool == Tool.Objects && _objectsTab == ObjectsTab.Lineside;

    /// The models in Content/Meshes/Lineside read, the first time a window wanting them is open: light_… and pole_…, by name.
    private void ReadLinesideModels()
    {
        _linesideModelsRead = true;
        var folder = ContentPath.Get(LinesideFolder);
        var names = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.glb").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        _linesideModels = [.. names.Where(n => n.StartsWith("light_", StringComparison.OrdinalIgnoreCase)),
            .. names.Where(n => n.StartsWith("pole_", StringComparison.OrdinalIgnoreCase))];
        _linesideModel ??= _linesideModels.FirstOrDefault();
    }

    /// A model's name as it's shown: past its kind (light_, pole_), words for its underscores, its first letter a capital.
    private static string ModelName(string model)
    {
        var at = model.StartsWith("pole_", StringComparison.OrdinalIgnoreCase) || model.StartsWith("light_", StringComparison.OrdinalIgnoreCase)
            ? model.IndexOf('_') + 1 : 0;
        var words = model[at..].Replace('_', ' ');
        return words.Length == 0 ? model : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// Models as a drop-down, under a heading (off if there are none).
    private static void ModelList(string title, string id, string[] models, ref string? picked, float width)
    {
        Section(title);
        ImGui.BeginDisabled(models.Length == 0);
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(id, picked is null ? "" : ModelName(picked)))
        {
            foreach (var model in models)
                if (ImGui.Selectable(ModelName(model), model == picked))
                    picked = model;
            ImGui.EndCombo();
        }

        ImGui.EndDisabled();
    }

    /// Place or Edit, a row of two across the top of a window; whether it's Place.
    private static bool PlaceEditRow(string id, bool placing, float width)
    {
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment($"Place##{id}", placing, half, Accent))
            placing = true;
        ImGui.SameLine();
        if (Segment($"Edit##{id}", !placing, half, Accent))
            placing = false;
        return placing;
    }

    /// What the Objects tool's working on.
    private enum ObjectsTab { Structures, Lineside, Vegetation }
    private ObjectsTab _objectsTab = ObjectsTab.Structures;
    private bool _objectsPlace = true;

    /// The Objects window: Place or Edit; Object, Structure, Light & Utility or Vegetation; then that's own settings: for structures the
    /// model, how it's turned and sized; for lights and poles, where they go (Free, Trackside, Roadside), Mode (Single or Fence, a fence
    /// trackside), the model, and how they're turned (free) or how far off the track and a fence's spacing (trackside); for vegetation,
    /// Mode (Paint or Erase), the kind and the brush.
    private void DrawObjectsWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Objects", width))
            return;
        if (!_linesideModelsRead)
            ReadLinesideModels();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        var third = new float2((width - S(16f)) / 3f, 0f);
        _objectsPlace = PlaceEditRow("objects", _objectsPlace, width);

        Section("Object");
        var tab = SegmentRow("objectstab", ["Structure", "Light & Utility", "Vegetation"], (int)_objectsTab, width);
        if (tab >= 0)
            _objectsTab = (ObjectsTab)tab;

        ImGui.BeginDisabled(!_objectsPlace);
        switch (_objectsTab)
        {
            case ObjectsTab.Structures:
                ModelList("Model", "##structuremodel", StructureModels, ref _structureModel, width);
                Section("Placement");
                Slider("##structurerotation", "Rotation", ref _structureRotation, 0f, 360f, width, "0°");
                ImGui.Dummy(new float2(0f, S(2f)));
                Slider("##structurescale", "Scale", ref _structureScale, 0.5f, 2f, width, "0.00×");
                break;

            case ObjectsTab.Lineside:
            {
                // (Where: Roadside's to come, with roads.)
                Section("Where");
                foreach (var (at, name) in (ReadOnlySpan<(LinesideAt, string)>)[(LinesideAt.Free, "Free"), (LinesideAt.Trackside, "Trackside"), (LinesideAt.Roadside, "Roadside")])
                {
                    if (at != LinesideAt.Free)
                        ImGui.SameLine();
                    ImGui.BeginDisabled(at == LinesideAt.Roadside);
                    if (Segment($"{name}##linesideat", _objectsPlace && _linesideAt == at, third, Accent))
                        _linesideAt = at;
                    ImGui.EndDisabled();
                }

                var trackside = _linesideAt == LinesideAt.Trackside;
                if (!trackside)
                    _linesideFence = false;
                Section("Mode");
                if (Segment("Single##linesidemode", _objectsPlace && !_linesideFence, half, Accent))
                    _linesideFence = false;
                ImGui.SameLine();
                ImGui.BeginDisabled(!trackside);
                if (Segment("Fence##linesidemode", _objectsPlace && _linesideFence, half, Accent))
                    _linesideFence = true;
                ImGui.EndDisabled();

                ModelList("Model", "##linesidemodel", _linesideModels, ref _linesideModel, width);
                Section("Placement");
                if (trackside)
                {
                    Slider("##linesideoffset", "Off the track", ref _linesideOffset, 1.5f, 40f, width, "", true, v => Units.Length(v));
                    if (_linesideFence)
                    {
                        ImGui.Dummy(new float2(0f, S(2f)));
                        Slider("##linesidespacing", "Spacing", ref _linesideSpacing, 3f, 300f, width, "", true, v => Units.Length(v));
                    }
                }
                else
                    Slider("##linesiderotation", "Rotation", ref _linesideRotation, 0f, 360f, width, "0°");

                break;
            }

            default:
                Section("Mode");
                if (Segment("Paint##vegetation", _objectsPlace && _vegetationPaint, half, Accent))
                    _vegetationPaint = true;
                ImGui.SameLine();
                if (Segment("Erase##vegetation", _objectsPlace && !_vegetationPaint, half, Accent))
                    _vegetationPaint = false;
                ModelList("Kind", "##vegetationkind", VegetationKinds, ref _vegetationKind, width);
                BrushRows("vegetation", ref _vegetationSize, ref _vegetationStrength, width);
                break;
        }

        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// A row of choices as wide as given, each as wide as its label needs and the rest shared out; the one clicked, or -1.
    private static int SegmentRow(string id, string[] labels, int on, float width)
    {
        var padding = ImGui.GetStyle().FramePadding.X * 2f;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var needs = labels.Select(l => ImGui.CalcTextSize(l).X + padding).ToArray();
        var spare = Math.Max(0f, width - needs.Sum() - gap * (labels.Length - 1)) / labels.Length;
        var clicked = -1;
        for (var k = 0; k < labels.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{labels[k]}##{id}{k}", on == k, new float2(needs[k] + spare, 0f), Accent))
                clicked = k;
        }

        return clicked;
    }

    // --- Where they'd go (shown only; nothing's kept yet). ---

    /// Where a fence started (the segment, how far along, and the place clicked, for which side), if one's being drawn; the lights or
    /// poles that would go down this frame (each with the way the track goes by it and whether it's on its left); the structure that
    /// would, if one would (where).
    private (TrackSegment Segment, double T, (double X, double Z) Clicked)? _fenceStart;
    private readonly List<((double X, double Z) At, (double X, double Z) Way, bool Left)> _linesideGhost = [];
    private (double X, double Z)? _structureGhost, _freeLinesideGhost;

    /// How near the pointer has to be to track on screen for a light or pole to go by it, pixels; how tall they're drawn, metres; a
    /// structure's footprint at scale 1, metres.
    private const float LinesidePickPixels = 60f;
    private const double PoleHeight = 9.0, LightHeight = 8.0, StructureLength = 14.0, StructureWidth = 9.0;

    /// Once a frame in 3D with an object tool: placing, where they'd go worked out and a click puts them down; editing, a click selects
    /// one and Delete takes it away.
    private void ObjectsInput(bool over)
    {
        _linesideGhost.Clear();
        (_structureGhost, _freeLinesideGhost) = (null, null);
        var objectTool = _tool == Tool.Objects && _objectsTab != ObjectsTab.Vegetation;
        var placing = objectTool && _world3D && _terrain is not null && _objectsPlace;
        if (!placing || !OnLineside || !_linesideFence)
            _fenceStart = null;
        var io = ImGui.GetIO();
        if (objectTool && !placing && _world3D && _terrain is { } edited)
        {
            if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ObjectKept() && _selectedObject is { } doomed)
            {
                BeginChange();
                _network.RemoveObject(doomed);
                EndChange();
                _selectedObject = null;
            }

            if (over && !_looking && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                ClearSelection();
                _selectedObject = ObjectUnderPointer(io.MousePos, edited.Source, _viewport.Min, _viewport.Max - _viewport.Min);
            }

            return;
        }

        if (!placing)
            return;
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)))
            _fenceStart = null;
        if (!over || _looking || _pointerGround is not { } ground)
            return;
        var source = _terrain!.Source;
        var p = ToRoute(source, ground.X, ground.Z);
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        // (Anywhere: a structure, or a light or pole set free.)
        if (!OnLineside || _linesideAt == LinesideAt.Free)
        {
            var structure = !OnLineside;
            if (structure)
                _structureGhost = p;
            else
                _freeLinesideGhost = p;
            if (clicked && (structure ? _structureModel : _linesideModel) is { } model)
            {
                BeginChange();
                _selectedObject = _network.PlaceObject(new RouteObject
                {
                    Kind = structure ? ObjectKind.Structure : IsLight(model) ? ObjectKind.Light : ObjectKind.Pole, Model = model,
                    X = p.X, Y = HeightAt(source)(p.X, p.Z), Z = p.Z, Heading = structure ? _structureRotation : _linesideRotation,
                    Scale = structure ? _structureScale : 1.0,
                });
                EndChange();
            }

            return;
        }

        if (_linesideAt != LinesideAt.Trackside)
            return;
        if (_fenceStart is { } start && _network.Segments.ContainsKey(start.Segment.Id))
        {
            FenceGhost(start, p);
            if (clicked)
            {
                PlaceLineside(source);
                _fenceStart = null;
            }

            return;
        }

        var reach = S(LinesidePickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / (_viewport.Max - _viewport.Min).Y;
        if (_visibleSegments.Where(s => s.Part.DistanceTo(p) < reach).MinBy(s => s.Part.DistanceTo(p)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(p);
        var foot = segment.Part.At(t);
        var way = segment.Part.DirectionAt(t);
        var left = JunctionGeometry.LeftOf(way);
        var onLeft = (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0.0;
        _linesideGhost.Add((Beside(foot, way, onLeft, _linesideOffset), way, onLeft));
        if (!clicked)
            return;
        if (_linesideFence)
            _fenceStart = (segment, t, p);
        else
            PlaceLineside(source);
    }

    /// The lights or poles where they'd go by the track put down, as one change.
    private void PlaceLineside(TerrainSource source)
    {
        if (_linesideGhost.Count == 0 || _linesideModel is not { } model)
            return;
        var kind = IsLight(model) ? ObjectKind.Light : ObjectKind.Pole;
        BeginChange();
        foreach (var (at, way, onLeft) in _linesideGhost)
            _selectedObject = _network.PlaceObject(new RouteObject
            {
                Kind = kind, Model = model, X = at.X, Y = HeightAt(source)(at.X, at.Z), Z = at.Z,
                Heading = TrackNetwork.FacingBy(kind, way, onLeft), Offset = _linesideOffset,
            });
        EndChange();
        if (_linesideGhost.Count > 1)
            _selectedObject = null;
    }

    /// The object under the pointer: its foot (or its post) within reach on screen.
    private RouteObject? ObjectUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        RouteObject? best = null;
        var nearest = S(EndPickPixels);
        foreach (var routeObject in _visibleObjects)
        {
            var at = (routeObject.X, routeObject.Z);
            if (Project(Ground(source, at), origin, size) is not { } foot)
                continue;
            var top = routeObject.Kind == ObjectKind.Structure ? foot
                : Project(Lifted(source, at, routeObject.Kind == ObjectKind.Light ? LightHeight : PoleHeight), origin, size) ?? foot;
            var distance = DistanceToLine(mouse, foot, top);
            if (distance < nearest)
                (best, nearest) = (routeObject, distance);
        }

        return best;
    }

    /// A place so far off the track to a side of it, the track going a way there.
    private static (double X, double Z) Beside((double X, double Z) on, (double X, double Z) way, bool left, double offset)
    {
        var side = JunctionGeometry.LeftOf(way);
        var k = left ? offset : -offset;
        return (on.X + side.X * k, on.Z + side.Z * k);
    }

    /// A fence from where it started along the track, whichever way gets nearer the pointer, as far as beside it: one every spacing,
    /// on the side it was started on.
    private void FenceGhost((TrackSegment Segment, double T, (double X, double Z) Clicked) start, (double X, double Z) p)
    {
        (bool Forward, double Length, double Distance) best = (true, 0.0, double.MaxValue);
        foreach (var forward in (ReadOnlySpan<bool>)[true, false])
        {
            var walked = 0.0;
            foreach (var (_, part) in TrackNetwork.Walk(start.Segment, start.T, forward))
            {
                var distance = part.DistanceTo(p);
                if (distance < best.Distance)
                    best = (forward, walked + part.NearestShare(p) * part.Length, distance);
                walked += part.Length;
                if (walked > 20000.0)
                    break;
            }
        }

        var first = start.Segment.Part.At(start.T);
        var startWay = start.Segment.Part.DirectionAt(start.T);
        if (!best.Forward)
            startWay = (-startWay.X, -startWay.Z);
        var left = JunctionGeometry.LeftOf(startWay);
        var onLeft = (start.Clicked.X - first.X) * left.X + (start.Clicked.Z - first.Z) * left.Z >= 0.0;

        var count = Math.Min((int)(best.Length / Math.Max(_linesideSpacing, 1f)), 2000);
        var (k, walkedTo) = (0, 0.0);
        foreach (var (_, part) in TrackNetwork.Walk(start.Segment, start.T, best.Forward))
        {
            for (; k <= count && k * _linesideSpacing <= walkedTo + part.Length + 1e-6; k++)
            {
                var t = Math.Clamp((k * _linesideSpacing - walkedTo) / Math.Max(part.Length, 1e-9), 0.0, 1.0);
                var way = part.DirectionAt(t);
                _linesideGhost.Add((Beside(part.At(t), way, onLeft, _linesideOffset), way, onLeft));
            }

            walkedTo += part.Length;
            if (k > count)
                break;
        }
    }

    /// Every object on screen as it'd be placed (the one selected in the accent), and where new ones would go, faint.
    private void DrawObjects(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var selected = ObjectKept() ? _selectedObject : null;
        foreach (var o in _visibleObjects)
        {
            var color = ReferenceEquals(o, selected) ? Accent : Rgba.Hex(0xD8DADF);
            if (o.Kind == ObjectKind.Structure)
                Footprint(draw, source, (o.X, o.Z), o.Heading, o.Scale, color, origin, size);
            else
            {
                // (Its post's crossarm across the track a pole faces along; a light's arm the way it faces.)
                var facing = TrackNetwork.WayOf(o.Heading);
                var way = o.Kind == ObjectKind.Pole ? facing : (facing.Z, -facing.X);
                Lineside(draw, source, (o.X, o.Z), way, o.Kind == ObjectKind.Light ? facing : null, o.Kind == ObjectKind.Light, color, origin, size);
            }
        }

        var faint = Rgba.White.WithAlpha(0.7f);
        foreach (var (at, way, onLeft) in _linesideGhost)
        {
            var across = JunctionGeometry.LeftOf(way);
            var toward = onLeft ? (-across.X, -across.Z) : across;
            Lineside(draw, source, at, way, toward, IsLight(_linesideModel), faint, origin, size);
        }

        if (_freeLinesideGhost is { } free)
        {
            var facing = TrackNetwork.WayOf(_linesideRotation);
            var light = IsLight(_linesideModel);
            Lineside(draw, source, free, light ? (facing.Z, -facing.X) : facing, light ? facing : null, light, faint, origin, size);
        }

        if (_structureGhost is { } here)
            Footprint(draw, source, here, _structureRotation, _structureScale, faint, origin, size);
    }

    /// A pole (a post, its crossarm across a way) or a light (a post, its arm out a way towards the track, its lamp).
    private void Lineside(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, (double X, double Z) way, (double X, double Z)? toward,
        bool light, Rgba color, float2 origin, float2 size)
    {
        var height = light ? LightHeight : PoleHeight;
        if (Project(Ground(source, at), origin, size) is not { } foot || Project(Lifted(source, at, height), origin, size) is not { } top)
            return;
        draw.AddLine(foot, top, Rgba.Hex(0x101114, 0.6f), S(4f));
        draw.AddLine(foot, top, color, S(2f));
        if (light && toward is { } t)
        {
            if (Project(Lifted(source, (at.X + t.X * 2.5, at.Z + t.Z * 2.5), height), origin, size) is { } arm)
            {
                draw.AddLine(top, arm, color, S(2f));
                draw.AddCircleFilled(arm, S(3f), Rgba.Hex(0xFFE08A, 0.9f));
            }

            return;
        }

        var across = JunctionGeometry.LeftOf(way);
        if (Project(Lifted(source, (at.X + across.X * 1.2, at.Z + across.Z * 1.2), height - 0.6), origin, size) is { } a &&
            Project(Lifted(source, (at.X - across.X * 1.2, at.Z - across.Z * 1.2), height - 0.6), origin, size) is { } b)
            draw.AddLine(a, b, color, S(2f));
    }

    /// A structure's footprint, turned clockwise from north (its front the long side to the south of it unturned) and sized, with a
    /// tick on its front.
    private void Footprint(ImDrawListPtr draw, TerrainSource source, (double X, double Z) here, double rotation, double scale, Rgba color, float2 origin,
        float2 size)
    {
        var forward = TrackNetwork.WayOf(rotation);
        var side = JunctionGeometry.LeftOf(forward);
        var (l, w) = (StructureLength * 0.5 * scale, StructureWidth * 0.5 * scale);
        (double X, double Z) Corner(double a, double b) => (here.X + side.X * a + forward.X * b, here.Z + side.Z * a + forward.Z * b);
        var corners = new[] { Corner(-l, -w), Corner(l, -w), Corner(l, w), Corner(-l, w) }.Select(c => Project(Ground(source, c), origin, size)).ToArray();
        if (corners.Any(c => c is null))
            return;
        for (var k = 0; k < 4; k++)
            draw.AddLine(corners[k]!.Value, corners[(k + 1) % 4]!.Value, color, S(2f));
        if (Project(Ground(source, Corner(0.0, w)), origin, size) is { } front && Project(Ground(source, Corner(0.0, w + 3.0 * scale)), origin, size) is { } tick)
            draw.AddLine(front, tick, color, S(2f));
    }

    /// The object selected, in the Inspector: its model and kind; how it stands (by the track, so far off, or free; facing, size);
    /// where it is.
    private void InspectObject(RouteObject routeObject, float width)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        Title(ObjectName(routeObject), routeObject.Kind.ToString());
        Heading("Details");
        Rows("##object",
        [
            ("Kind", routeObject.Kind.ToString()), ("Model", routeObject.Model),
            ("Stands", routeObject.ByTrack ? $"By the track, {Units.Length(routeObject.Offset)} off" : "Free"),
            ("Facing", string.Create(c, $"{routeObject.Heading:0.0}°")), ("Scale", string.Create(c, $"{routeObject.Scale:0.00}×")),
        ], width);
        Location((routeObject.X, routeObject.Z), routeObject.Y, width);
    }
}
