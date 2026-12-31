using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using Highball.App;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The tools that place objects, laid out as the Track and Signalling windows (Place or Edit across the top, then the tool's own):
/// Lights & Utility (lights, and poles: telegraph, telecom, distribution) stand by the track, one at a click or a fence of them on
/// along it, so far off it, or anywhere; their models are Content/Meshes/Lights' and Utility's (light_…, pole_…). Buildings stand
/// anywhere, turned and sized; their models are stand-ins for now.
///
/// Placing shows where they'd go, faint, and a click puts them down (TrackNetwork.Objects), each one change to undo: a light or pole
/// by the track nearest the pointer, on the pointer's side; a fence of them from a click along the track towards the pointer, put
/// down by a second click (Delete or Backspace lets it go), a fence of poles wired pole to pole (on from a pole of theirs it starts or
/// ends at); a structure at the pointer, turned and sized. Wire: a click on a pole, then on another (of any kind), strings a span between
/// them, and on from there to the next clicked; a click on a span selects it, Delete takes it down (or, with none selected, lets the
/// wiring go). Edit: a click on one selects it, shown in the Inspector; Delete takes it away (a pole's spans with it). Every object on
/// screen is drawn as it'd be placed, the one selected in the accent.
public sealed partial class EditorScreen
{
    /// Lights and utility poles: one at a click, a fence of them (along the track or a laid road), or wiring poles together; where they
    /// go (Free: anywhere, turned as set; Trackside: by the track, so far off its middle; Roadside: by the road, so far past its paved
    /// edge), the models (light_… and pole_…) and the one picked, how far off the track and past the road's edge they stand and a fence's
    /// spacing (metres).
    private enum LinesideMode { Single, Fence, Wire }
    private enum LinesideAt { Free, Trackside, Roadside }
    private LinesideMode _linesideMode;
    private LinesideAt _linesideAt = LinesideAt.Trackside;
    private bool Fencing => _linesideMode == LinesideMode.Fence;
    private string[] _linesideModels = [];
    private string? _linesideModel;
    private float _linesideOffset = 4.5f, _linesideRoadOffset = 1.8f, _linesideSpacing = 50f;
    private bool _linesideModelsRead;

    /// Whether a model's a light's (else a pole's).
    private static bool IsLight(string? model) => model?.StartsWith("light_", StringComparison.OrdinalIgnoreCase) ?? false;
    private static readonly string[] LinesideFolders = ["Meshes/Lights", "Meshes/Utility"];

    /// Buildings, props and vehicles: the group shown and its models (PlacedFiles), and the one picked (each group's kept); where
    /// they go (Free: anywhere; Roadside: beside the road nearest, its front toward it, so far past its edge) and which way they're
    /// turned (degrees: their front facing the way it's set to, or turned from the road by that); their pictures (Meshes/Previews/<name>.png,
    /// Tools/Trainz/building_previews.py's).
    private PlacedGroup _placedGroup = PlacedGroup.Structures;
    private string[] _structureModels = [];
    private readonly Dictionary<PlacedGroup, string?> _placedPicks = [];
    private bool _buildingModelsRead;
    private static readonly (PlacedGroup Group, string Name)[] PlacedGroups = [(PlacedGroup.Structures, "Structures"), (PlacedGroup.Props, "Props"), (PlacedGroup.Vehicles, "Vehicles")];
    private string? _structureModel;
    private enum BuildingAt { Free, Roadside }
    private BuildingAt _buildingAt = BuildingAt.Roadside;
    private float _buildingOffset = 3f;
    /// Which way the building's front faces (a bearing), or it's turned from the road, degrees; and where the mouse went down to place it
    /// (on the ground, on screen), if it's held there turning it.
    private float _buildingTurn;
    private ((double X, double Z) At, float2 Mouse)? _buildingHeld;
    private readonly PictureFiles _buildingPictures = new(PlacedFiles.Previews, "buildings.preview");

    /// Where the building being placed would go: its foot, the way its front faces (a bearing), its footprint (its own axes), and the
    /// free end it'd be joined to, if it would.
    private ((double X, double Z) At, double Heading, (double MinX, double MinZ, double MaxX, double MaxZ) Footprint, TrackNode? End)? _buildingGhost;

    /// The tracks the building picked brings with it (none, it has none).
    private IReadOnlyList<BuildingTrack> BuildingTracks => _structureModel is { } model && _world.Renderer is { } renderer ? renderer.Buildings.TracksOf(model) : [];

    /// Degrees, from 0 up to 360.
    private static float Turned(float degrees) => (degrees % 360f + 360f) % 360f;

    /// A building's footprint in its own axes (its model's), if it has a model.
    private (double MinX, double MinZ, double MaxX, double MaxZ)? FootprintOf(string model) => _world.Renderer?.Buildings.FootprintOf(model);

    /// The group shown's models read.
    private void ReadBuildingModels()
    {
        _buildingModelsRead = true;
        // (Not the derails': those go on the track, with the Derail tool.)
        _structureModels = [.. PlacedFiles.NamesIn(_placedGroup).Where(n => !TrackNetwork.IsDerail(n))];
        _structureModel ??= _structureModels.FirstOrDefault();
    }

    /// Another group shown, the model last picked in it picked again (or its first).
    private void ShowPlacedGroup(PlacedGroup group)
    {
        if (group == _placedGroup)
            return;
        _placedPicks[_placedGroup] = _structureModel;
        _placedGroup = group;
        _structureModel = _placedPicks.GetValueOrDefault(group);
        ReadBuildingModels();
    }

    private string PlacedGroupName => PlacedGroups.First(g => g.Group == _placedGroup).Name;

    /// The object selected, if one is; the objects in tiles on screen this frame.
    private RouteObject? _selectedObject;
    private readonly List<RouteObject> _visibleObjects = [];

    /// Whether the object selected is still there as it was.
    private bool ObjectKept() => _selectedObject is { } o && _world.Track.Objects.TryGetValue(o.Id, out var known) && ReferenceEquals(known, o);

    /// Nothing selected, of any kind.
    private void ClearSelection()
    {
        (_selected, _selectedRun, _selectedJunction, _selectedCircuit, _selectedJoint, _selectedSignal, _selectedObject) = (null, null, null, null, null, null, null);
        (_selectedRoad, _selectedRoadNode, _selectedArea) = (null, null, null);
    }

    /// An object's model as it's shown.
    private static string ObjectName(RouteObject routeObject) => routeObject.Kind switch { ObjectKind.Derail => "Derail", ObjectKind.WorkSign => "Men at work sign", _ => ModelName(routeObject.Model) };

    /// Whether it's the Lights & Utility tool that's on; or either object tool (it, or Buildings).
    private bool OnLineside => _tool == Tool.Lineside;
    private bool ObjectTool => _tool is Tool.Lineside or Tool.Buildings or Tool.Signage;
    private bool OnSignage => _tool == Tool.Signage;

    /// Whether an object's one the tool that's on works with (lights and poles, or buildings).
    private bool OfTool(RouteObject routeObject) => OnLineside ? routeObject.Kind is ObjectKind.Light or ObjectKind.Pole
        : OnSignage ? routeObject.Kind == ObjectKind.Sign : routeObject.Kind == ObjectKind.Structure;

    /// Signage: the sign packs' signs (SignMeshes.Names), and the one picked; where they go (Roadside: beside the road nearest, in line
    /// with it, facing the traffic coming on that side; Trackside: beside the track nearest, kept beside it, facing it or along it as
    /// the sign does, along it towards the camera; Free: anywhere, facing the camera) and how far past the road's edge (metres: 6 ft, as
    /// the MUTCD has it) or off the track; the textures the signs' pictures are drawn with.
    private enum SignAt { Roadside, Trackside, Free }
    private string? _signModel;
    private SignAt _signAt = SignAt.Roadside;
    private float _signOffset = 1.8f, _signTrackOffset = 3.5f;

    /// Mileposts placed by the track: their prefix, the number the next one placed has, and whether it places one every mile on from
    /// there along the track (away from the camera, counting up: Walk, straight on through junctions), and how many.
    private string _milepostPrefix = "";
    private double _milepostNumber;
    private bool _milepostEvery;
    private float _milepostCount = 10f;

    /// A mile (metres).
    private const double Mile = 1609.344;

    /// The signs that'd go down by the track at a click, where they'd be.
    private readonly List<RouteObject> _signGhosts = [];
    private readonly PreviewTextures _signPictures = new(() => SignMeshes.PreviewImages, "signage.preview");

    /// The textures a window's pictures are drawn with (the images its models' pictures name, by number), each made the first time
    /// it's wanted (shrunk to PictureSize across at most, a couple a frame so a list scrolled into view doesn't stall), and plain white
    /// (for what has no image, or whose image isn't made yet).
    private sealed class PreviewTextures(Func<IReadOnlyList<byte[]>> images, string name)
    {
        private const int PictureSize = 256, MadeAFrame = 2;
        private readonly Dictionary<int, ImTextureRef> _made = [];
        private readonly List<Texture2D> _textures = [];
        private ImTextureRef? _white;
        private (int Frame, int Made) _today;

        public ImTextureRef White => _white ??= Add(Texture2D.Solid(new byte4(255, 255, 255, 255)));

        /// An image's texture, if it's made (or can be this frame).
        public ImTextureRef? Of(int image)
        {
            if (image < 0)
                return null;
            if (_made.TryGetValue(image, out var known))
                return known;
            var frame = ImGui.GetFrameCount();
            if (_today.Frame != frame)
                _today = (frame, 0);
            var all = images();
            if (image >= all.Count || _today.Made >= MadeAFrame)
                return null;
            _today.Made++;
            Texture2D texture;
            try
            {
                using var decoded = Brutal.StbApi.Stb.LoadFromMemory(all[image], 4);
                var (w, h, pixels) = Shrunk(decoded.Width, decoded.Height, decoded.AsSpan());
                texture = Texture2D.FromPixels(w, h, pixels, true, true, srgb: true, name: name);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
            {
                RailWerkz.Core.Logging.Log.Warn($"{name}: {e.Message}");
                texture = Texture2D.Solid(new byte4(255, 255, 255, 255));
            }

            return _made[image] = Add(texture);
        }

        private ImTextureRef Add(Texture2D texture)
        {
            _textures.Add(texture);
            return Game.Instance.AddTexture(texture);
        }

        /// An image (RGBA) shrunk by whole steps (each pixel the mean of a square of them) to PictureSize across at most.
        private static (int Width, int Height, byte[] Pixels) Shrunk(int width, int height, ReadOnlySpan<byte> pixels)
        {
            var step = Math.Max(1, (int)Math.Ceiling(Math.Max(width, height) / (double)PictureSize));
            var (w, h) = (Math.Max(1, width / step), Math.Max(1, height / step));
            var shrunk = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    for (var c = 0; c < 4; c++)
                    {
                        var sum = 0;
                        for (var dy = 0; dy < step; dy++)
                            for (var dx = 0; dx < step; dx++)
                                sum += pixels[((y * step + dy) * width + x * step + dx) * 4 + c];
                        shrunk[(y * w + x) * 4 + c] = (byte)(sum / (step * step));
                    }

            return (w, h, shrunk);
        }
    }

    /// How far a road has to be from the pointer for a sign to go beside it (metres).
    private const double SignRoadReach = 40.0;

    /// The Signage window: Place or Edit; placing, where they go (and how far past the road's edge), the sign, and its face.
    private void DrawSignageWindow()
    {
        // (Editing's done on what's selected, in the Inspector: a band only to place.)
        if (!_objectsPlace)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Signage", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        var names = SignMeshes.Names;
        _signModel ??= names.FirstOrDefault();
        if (_objectsPlace)
        {
            Section("Placement");
            var third = new float2((width - S(16f)) / 3f, 0f);
            if (Segment("Roadside##signat", _signAt == SignAt.Roadside, third, Accent))
                _signAt = SignAt.Roadside;
            ImGui.SameLine();
            if (Segment("Trackside##signat", _signAt == SignAt.Trackside, third, Accent))
                _signAt = SignAt.Trackside;
            ImGui.SameLine();
            if (Segment("Free##signat", _signAt == SignAt.Free, third, Accent))
                _signAt = SignAt.Free;
            if (_signAt == SignAt.Roadside)
                Slider("##signoffset", "Past the road's edge", ref _signOffset, 0.3f, 6f, width, "", true, v => Units.Length(v));
            else if (_signAt == SignAt.Trackside)
                Slider("##signtrackoffset", "Off the track", ref _signTrackOffset, 1.5f, 15f, width, "", true, v => Units.Length(v));
            if (_signAt == SignAt.Trackside && _signModel == SignMeshes.Milepost)
                MilepostRows(width);
            // (Picked here or from the Project's tiles.)
            ModelList("Sign", "##signmodel", names, ref _signModel, width);
        }

        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// The Signage window's mileposts: their prefix and the next one's number, and whether one goes every mile on, and how many.
    private void MilepostRows(float width)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        Section("Mileposts");
        ImGui.TextColored(TextDim.Float4, "Prefix");
        if (TextBox("milepostprefix", _milepostPrefix, width, 16) is { } prefix)
            _milepostPrefix = prefix;
        ImGui.TextColored(TextDim.Float4, "Number");
        if (TextBox("milepostnumber", NumberText(_milepostNumber), width, 16) is { } typed
            && double.TryParse(typed, System.Globalization.NumberStyles.Float, c, out var number))
            _milepostNumber = Math.Round(number, 1);
        Toggle("##milepostevery", "Every mile from here", ref _milepostEvery, width);
        if (_milepostEvery)
            Slider("##milepostcount", "How many", ref _milepostCount, 2f, 50f, width, "0");
    }

    /// A milepost's number as it's written on it: whole, or to a tenth.
    private static string NumberText(double number) => number.ToString(number == Math.Round(number) ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// Placing a sign by the track: beside the track nearest the pointer (on screen), on the pointer's side, so far off it; a milepost
    /// with its prefix and number (and, every mile, as many more on along the track, counting up away from the camera), a speed sign
    /// with the track's speed limit, a track sign with its name. Put down at a click, as one change. A milepost with the pointer on one
    /// of the FRA's (FraMileposts, as the Signage tool shows them) goes beside the track nearest that instead, with its number.
    private void SignTracksideInput((double X, double Z) p, (double X, double Y, double Z) ground, TerrainSource source, bool clicked)
    {
        if (_signModel is not { } model)
            return;
        var (at, number) = (p, _milepostNumber);
        var reach = S(LinesidePickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / (_viewport.Max - _viewport.Min).Y;
        if (model == SignMeshes.Milepost && FraMilepostUnder(ImGui.GetIO().MousePos, source) is { } fra)
            (at, number, reach) = ((fra.X, fra.Z), fra.Number, FraSnap);
        if (_visibleSegments.Where(s => s.Part.DistanceTo(at) < reach).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(at);
        var (foot, segmentWay) = (segment.Part.At(t), segment.Part.DirectionAt(t));
        var camera = source.ToRoute(_camera.X, _camera.Z);
        var forward = segmentWay.X * (p.X - camera.X) + segmentWay.Z * (p.Z - camera.Z) >= 0.0;
        var left = JunctionGeometry.LeftOf(segmentWay);
        var onLeft = ((p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0.0) == forward;
        var count = model == SignMeshes.Milepost && _milepostEvery ? (int)Math.Round(_milepostCount) : 1;
        var heading = TrackNetwork.BearingOf(Unit((camera.X - p.X, camera.Z - p.Z)));
        var walked = 0.0;
        foreach (var (s, part) in TrackNetwork.Walk(segment, t, forward))
        {
            while (_signGhosts.Count < count && _signGhosts.Count * Mile <= walked + part.Length)
            {
                var share = (_signGhosts.Count * Mile - walked) / Math.Max(part.Length, 1e-9);
                var way = part.DirectionAt(share);
                var (x, z) = Beside(part.At(share), way, onLeft, _signTrackOffset);
                heading = TrackNetwork.FacingBy(ObjectKind.Sign, model, heading, way, onLeft);
                var text = model switch
                {
                    SignMeshes.Milepost => $"{_milepostPrefix}\n{NumberText(number + _signGhosts.Count)}",
                    SignMeshes.SpeedSign => s.SpeedLimit?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    SignMeshes.TrackSign => s.Name ?? "",
                    _ => "",
                };
                _signGhosts.Add(new RouteObject
                {
                    Kind = ObjectKind.Sign, Model = model, X = x, Y = HeightAt(source)(x, z), Z = z, Heading = heading, Offset = _signTrackOffset, Text = text,
                });
            }

            if (_signGhosts.Count >= count)
                break;
            walked += part.Length;
        }

        if (!clicked || _signGhosts.Count == 0)
            return;
        BeginChange();
        foreach (var ghost in _signGhosts)
            _selectedObject = _world.Track.PlaceObject(ghost);
        EndChange();
        if (_signGhosts.Count > 1)
            _selectedObject = null;
        if (model == SignMeshes.Milepost)
            _milepostNumber = number + _signGhosts.Count;
    }

    /// A model's picture drawn into a box: what it's framed on as big as fits (a little round it), what's past the box cut off; each
    /// triangle in its image (white, its colour, till that's made). Always drawn.
    private static bool DrawPicture(ImDrawListPtr draw, Preview preview, PreviewTextures pictures, float2 min, float2 max)
    {
        var size = preview.Max - preview.Min;
        var scale = MathF.Min((max.X - min.X) / MathF.Max(size.X, 1e-3f), (max.Y - min.Y) / MathF.Max(size.Y, 1e-3f)) * 0.94f;
        var middle = (min + max) * 0.5f;
        var centre = (preview.Min + preview.Max) * 0.5f;
        float2 At(float2 p) => new(middle.X + (p.X - centre.X) * scale, middle.Y - (p.Y - centre.Y) * scale);
        draw.PushClipRect(min, max, true);
        ImTextureRef? bound = null;
        foreach (var t in preview.Triangles)
        {
            var image = pictures.Of(t.Image);
            var texture = image ?? pictures.White;
            if (bound is not { } b || !b.Equals(texture))
            {
                if (bound is not null)
                    draw.PopTexture();
                draw.PushTexture(texture);
                bound = texture;
            }

            // (Its colour; grey where its image isn't made yet.)
            var colour = image is null && t.Image >= 0 ? new Rgba(0.45f, 0.45f, 0.45f, 1f) : new Rgba(t.Colour.X, t.Colour.Y, t.Colour.Z, 1f);
            var (a, c, d) = (At(t.A), At(t.B), At(t.C));
            var (ua, uc, ud) = (t.UvA, t.UvB, t.UvC);
            draw.PrimReserve(3, 3);
            draw.PrimVtx(ref a, ref ua, colour);
            draw.PrimVtx(ref c, ref uc, colour);
            draw.PrimVtx(ref d, ref ud, colour);
        }

        if (bound is not null)
            draw.PopTexture();
        draw.PopClipRect();
        return true;
    }

    /// Pictures from image files (a folder under Content, each <name>.png), each made a texture the first time it's wanted (a few a
    /// frame, so a list scrolled into view doesn't stall); none where there's no file.
    private sealed class PictureFiles(string folder, string name)
    {
        private const int MadeAFrame = 4;
        private readonly Dictionary<string, (ImTextureRef Ref, float2 Size)?> _made = new(StringComparer.OrdinalIgnoreCase);
        private (int Frame, int Made) _today;

        /// A model's picture, if it has one (and it's made, or can be this frame).
        public (ImTextureRef Ref, float2 Size)? Of(string model)
        {
            if (_made.TryGetValue(model, out var known))
                return known;
            var frame = ImGui.GetFrameCount();
            if (_today.Frame != frame)
                _today = (frame, 0);
            if (_today.Made >= MadeAFrame)
                return null;
            _today.Made++;
            (ImTextureRef, float2)? made = null;
            // (One with options, as it is with none chosen: the picture of the model it's drawn from.)
            var path = ContentPath.Get($"{folder}/{ModelKinds.Of(model)?.Parts[0].Model ?? model}.png");
            try
            {
                if (File.Exists(path))
                {
                    using var image = Brutal.StbApi.Stb.Load(path, 4);
                    // (Not as sRGB: the UI draws colours as they are, so that would show it darkened.)
                    var texture = Texture2D.FromPixels(image.Width, image.Height, image.AsSpan(), true, false, name: name);
                    made = (Game.Instance.AddTexture(texture), new float2(image.Width, image.Height));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
            {
                RailWerkz.Core.Logging.Log.Warn($"{name}: {model}: {e.Message}");
            }

            return _made[model] = made;
        }

        /// A model's picture drawn into a box, as big as fits; whether it had one to draw.
        public bool Draw(ImDrawListPtr draw, string model, float2 min, float2 max)
        {
            if (Of(model) is not var (texture, size))
                return _made.ContainsKey(model) is false;
            var scale = MathF.Min((max.X - min.X) / size.X, (max.Y - min.Y) / size.Y);
            var shown = size * scale;
            var at = min + (max - min - shown) * 0.5f;
            draw.AddImage(texture, at, at + shown, new float2(0f, 0f), new float2(1f, 1f), Rgba.White);
            return true;
        }
    }

    /// A way as a unit vector (north where it's nothing).
    private static (double X, double Z) Unit((double X, double Z) v)
    {
        var length = Math.Sqrt(v.X * v.X + v.Z * v.Z);
        return length > 1e-9 ? (v.X / length, v.Z / length) : (0.0, -1.0);
    }

    /// Where a sign goes beside the road nearest a place (the route's metres: RoadBeside), so far past its paved edge on the place's side
    /// of it, facing the traffic that keeps to that side (coming toward it). Null with no road near.
    private (double X, double Z, double Heading)? Roadside((double X, double Z) p, TerrainSource source)
    {
        if (RoadBeside(p, source) is not { } road)
            return null;
        var (x, z) = Beside(road.At, road.Way, road.Left, road.Half + _signOffset);
        return (x, z, TrackNetwork.BearingOf(road.Left ? road.Way : (-road.Way.X, -road.Way.Z)));
    }

    /// The road nearest a place (the route's metres): the laid roads and crossings' roads, or with none of those near, the OpenStreetMap
    /// roads of the tiles round it, within SignRoadReach: the point on its middle nearest, the way it runs there, half its paved width,
    /// and whether the place is on its left. Null with no road near.
    private ((double X, double Z) At, (double X, double Z) Way, double Half, bool Left)? RoadBeside((double X, double Z) p, TerrainSource source)
    {
        (double Distance, (double X, double Z) At, (double X, double Z) Way, double Half)? best = null;
        void Consider((double X, double Z) a, (double X, double Z) b, double half)
        {
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var l2 = dx * dx + dz * dz;
            if (l2 < 1e-6)
                return;
            var t = Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / l2, 0.0, 1.0);
            var at = (a.X + dx * t, a.Z + dz * t);
            var distance = Math.Sqrt((p.X - at.Item1) * (p.X - at.Item1) + (p.Z - at.Item2) * (p.Z - at.Item2));
            if (distance > SignRoadReach || best is { } held && held.Distance <= distance)
                return;
            var length = Math.Sqrt(l2);
            best = (distance, at, (dx / length, dz / length), half);
        }

        // (The laid roads and the crossings' roads, each its own paved width; only where there's none of those near, the OpenStreetMap
        // roads, each as wide as its kind's preset (what a road laid along it is at first).)
        foreach (var segment in _world.Roads.SegmentsNear(p, SignRoadReach + 60.0))
        {
            var part = segment.Part;
            var steps = Math.Max(1, (int)Math.Ceiling(part.Length / 2.0));
            for (var k = 0; k < steps; k++)
                Consider(part.At(k / (double)steps), part.At((k + 1) / (double)steps), segment.Section.Outer);
        }

        foreach (var layout in _world.CrossingLayoutsNear(p, SignRoadReach, source))
            for (var s = layout.RoadFrom; s < layout.RoadTo; s += 2.0)
                Consider(layout.Point(s, 0.0), layout.Point(Math.Min(s + 2.0, layout.RoadTo), 0.0), layout.HalfWidth);
        var tile = Tiles.Under(p);
        for (var dj = -1; dj <= 1 && best is null; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                var (x0, z0) = (round.I * Tiles.Size, -round.J * Tiles.Size);
                foreach (var way in RoadWaysOf(round))
                    for (var k = 0; k + 3 < way.Points.Length; k += 2)
                        Consider((x0 + way.Points[k], z0 - way.Points[k + 1]), (x0 + way.Points[k + 2], z0 - way.Points[k + 3]),
                            RoadSection.Of(RoadSection.FromOsm(way)).Outer);
            }

        if (best is not { } road)
            return null;
        var left = JunctionGeometry.LeftOf(road.Way);
        return (road.At, road.Way, road.Half, (p.X - road.At.X) * left.X + (p.Z - road.At.Z) * left.Z >= 0.0);
    }

    /// The models in Content/Meshes (Lights, Utility) read, the first time a window wanting them is open: light_… and pole_…,
    /// by name.
    private void ReadLinesideModels()
    {
        _linesideModelsRead = true;
        var names = LinesideFolders.Select(f => Path.Combine(ContentPath.SourceRoot, f)).Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*.glb")).Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        _linesideModels = [.. names.Where(n => n.StartsWith("light_", StringComparison.OrdinalIgnoreCase)),
            .. names.Where(n => n.StartsWith("pole_", StringComparison.OrdinalIgnoreCase))];
        _linesideModel ??= _linesideModels.FirstOrDefault();
    }

    /// A model's name as it's shown: past its kind (light_, pole_), words for its underscores, its first letter a capital.
    private static string ModelName(string model)
    {
        if (ModelKinds.Find(model) is { } kind)
            return kind.Name;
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
    private static bool PlaceEditRow(string id, bool placing, float width, string place = "Place")
    {
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment($"{place}##{id}", placing, half, Accent))
            placing = true;
        ImGui.SameLine();
        if (Segment($"Edit##{id}", !placing, half, Accent))
            placing = false;
        return placing;
    }

    /// Whether the object tools place (or edit what's there).
    private bool _objectsPlace = true;

    /// The Buildings window: Place or Edit; placing, where they go (and how far past the road's edge), which way they're turned, and the
    /// building (a picture of each); editing, the building selected and turning it.
    private void DrawBuildingsWindow()
    {
        // (Editing's done on what's selected, in the Inspector: a band only to place.)
        if (!_objectsPlace)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Buildings", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        if (!_buildingModelsRead)
            ReadBuildingModels();
        if (_objectsPlace)
        {
            Section("Placement");
            var half = new float2((width - S(8f)) * 0.5f, 0f);
            if (Segment("Roadside##buildingat", _buildingAt == BuildingAt.Roadside, half, Accent))
                _buildingAt = BuildingAt.Roadside;
            ImGui.SameLine();
            if (Segment("Free##buildingat", _buildingAt == BuildingAt.Free, half, Accent))
                _buildingAt = BuildingAt.Free;
            if (_buildingAt == BuildingAt.Roadside)
                Slider("##buildingoffset", "Past the road's edge", ref _buildingOffset, 0f, 30f, width, "", true, v => Units.Length(v));
            Section(_buildingAt == BuildingAt.Roadside ? "Turned from the road" : "Facing");
            ImGui.SetNextItemWidth(width);
            var turn = _buildingTurn;
            if (ImGui.InputFloat("##buildingturn", ref turn, 1f, 15f, "%.1f°"))
                _buildingTurn = Turned(turn);
            Section("Kind");
            var third = new float2((width - S(16f)) / 3f, 0f);
            foreach (var (group, name) in PlacedGroups)
            {
                if (group != PlacedGroups[0].Group)
                    ImGui.SameLine();
                if (Segment($"{name}##placedgroup", _placedGroup == group, third, Accent))
                    ShowPlacedGroup(group);
            }

            ModelList("Model", "##buildingmodel", _structureModels, ref _structureModel, width);
        }
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// A vehicle's or prop's options (ModelKinds), each a row of its choices, in the Inspector: those it has as it is now, each change one to
    /// undo.
    private void OptionRows(RouteObject placed, float width)
    {
        if (ModelKinds.Of(placed.Whole) is not { } whole)
            return;
        Heading("Edit");
        foreach (var (option, choice) in whole.Chosen)
        {
            var picked = choice.Name;
            if (!KindRow(option.Shown, $"##option{option.Name}", [.. option.Choices.Select(c => (c.Name, c.Shown))], ref picked, width))
                continue;
            var changed = _world.Track.OnRails(placed with { Options = ModelKinds.With(placed, option.Name, picked) });
            BeginChange();
            _world.Track.Replace(placed, changed);
            EndChange();
            _selectedObject = changed;
            break;
        }
    }

    /// A building turned a quarter left or right, in the Inspector.
    private void BuildingTurnRows(RouteObject building, float width)
    {
        Heading("Turn");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        ImGui.BeginDisabled(_world.Track.IsJoined(building));
        foreach (var (label, by) in (ReadOnlySpan<(string, double)>)[("Turn left##buildingleft", -90.0), ("Turn right##buildingright", 90.0)])
        {
            if (by > 0.0)
                ImGui.SameLine();
            if (Segment(label, false, half, Accent))
            {
                var turned = building with { Heading = ((building.Heading + by) % 360.0 + 360.0) % 360.0 };
                BeginChange();
                _world.Track.Replace(building, turned);
                EndChange();
                _selectedObject = turned;
                break;
            }
        }

        ImGui.EndDisabled();
    }

    /// Placing a building: where it'd go (Free: at the pointer, facing as set; Roadside: beside the road nearest, its front toward it
    /// turned as set, its nearest side to the road so far past its edge; or, one with its own tracks, the pointer at a
    /// track's free end: on from that, joined to it; or, Free, at a track guide: a track of its along it; either way its front the way
    /// along nearest the way it's set to face), put down at a click, its tracks laid with it, as one change. Free, and not on a guide or
    /// an end, the mouse held and drawn away turns its front toward the pointer, and it's put down as the button's let go.
    private void BuildingInput((double X, double Z) p, TerrainSource source, bool clicked)
    {
        if (_structureModel is not { } model || FootprintOf(model) is not { } footprint)
            return;
        if (Bindings.Pressed("Building.TurnRound"))
            _buildingTurn = Turned(_buildingTurn + 180f);
        var mouse = ImGui.GetIO().MousePos;
        var turning = _buildingHeld;
        if (turning is { } held)
        {
            var (dx, dz) = (p.X - held.At.X, p.Z - held.At.Z);
            var (mx, my) = (mouse.X - held.Mouse.X, mouse.Y - held.Mouse.Y);
            if (mx * mx + my * my > S(12f) * S(12f) && dx * dx + dz * dz > 1.0)
                _buildingTurn = Turned((float)TrackNetwork.BearingOf((dx, dz)));
            p = held.At;
            // (Let go of: put down, but where that was missed, off the view.)
            clicked = ImGui.IsMouseReleased(ImGuiMouseButton.Left);
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                _buildingHeld = null;
        }

        var (at, heading) = (p, _buildingTurn % 360.0);
        double? height = null;
        var tracks = BuildingTracks;
        var end = tracks.Count > 0 && turning is null ? NearestNode(mouse, TrackNetwork.TakesBuilding) : null;
        if (end is not null && MovingModels.Of(model) is { Rim: { } rim })
        {
            // (A turntable: the track's end on its rim.)
            (at, height, heading) = _world.Track.TableAtEnd(end, rim, heading);
        }
        else if (end is not null)
        {
            (at, height, heading) = _world.Track.BuildingAtEnd(end, tracks, heading);
        }
        else if (turning is null && _buildingAt == BuildingAt.Free && _trackGuides && _pointerGround is { } ground && _world.Renderer is { } renderer &&
                 TrackNetwork.BuildingOnGuide((q, reach) =>
                 {
                     var (wx, wz) = source.FromRoute(q);
                     return renderer.Guides.NearestLine(wx, wz, reach) is var (near, along) ? (source.ToRoute(near.X, near.Z), along) : null;
                 }, p, SnapReach(ground, _viewport.Max - _viewport.Min), tracks, heading) is var (on, line))
            (at, heading) = (on, line);
        else if (_buildingAt == BuildingAt.Roadside)
        {
            if (RoadBeside(p, source) is not { } road)
                return;
            // (Toward the road from its side, the front turned from that; then how far its footprint reaches toward the road from its foot.)
            var left = JunctionGeometry.LeftOf(road.Way);
            var toward = road.Left ? (X: -left.X, Z: -left.Z) : left;
            heading = (TrackNetwork.BearingOf(toward) + _buildingTurn) % 360.0;
            var front = TrackNetwork.WayOf(heading);
            var across = (X: front.Z, Z: -front.X);
            var (lx, lz) = (toward.X * across.X + toward.Z * across.Z, toward.X * front.X + toward.Z * front.Z);
            var reach = new[] { (footprint.MinX, footprint.MinZ), (footprint.MaxX, footprint.MinZ), (footprint.MinX, footprint.MaxZ), (footprint.MaxX, footprint.MaxZ) }
                .Max(c => c.Item1 * lx + c.Item2 * lz);
            var away = road.Half + _buildingOffset + reach;
            at = (road.At.X - toward.X * away, road.At.Z - toward.Z * away);
        }
        else if (clicked && turning is null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            // (Free: put down as the button's let go, turned till then.)
            _buildingHeld = (p, mouse);
            clicked = false;
        }

        _buildingGhost = (at, heading, footprint, end);
        if (!clicked)
            return;
        BeginChange();
        _selectedObject = _world.Track.PlaceBuilding(new RouteObject
        {
            Kind = ObjectKind.Structure, Model = model, X = at.X, Y = height ?? HeightAt(source)(at.X, at.Z), Z = at.Z, Heading = heading,
        }, tracks, _world.Renderer?.Buildings.PolesOf(model));
        EndChange();
    }

    /// The Lights & Utility window: Place or Edit; Mode (Single, Fence or Wire); where they go (Free, Trackside, Roadside), the model,
    /// and how far off the track (trackside) or past the road's edge (roadside), and a fence's spacing.
    private void DrawLinesideWindow()
    {
        // (Editing's done on what's selected, in the Inspector: a band only to place.)
        if (!_objectsPlace)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Lights & Utility", ref width))
            return;
        if (!_linesideModelsRead)
            ReadLinesideModels();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (_objectsPlace)
            LinesideSettings(width, third);
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// The Lights & Utility window's settings, placing.
    private void LinesideSettings(float width, float2 third)
    {
        Section("Mode");
        foreach (var (mode, name) in (ReadOnlySpan<(LinesideMode, string)>)[(LinesideMode.Single, "Single"), (LinesideMode.Fence, "Row of poles"), (LinesideMode.Wire, "Wire")])
        {
            if (mode != LinesideMode.Single)
                ImGui.SameLine();
            if (Segment($"{name}##linesidemode", _linesideMode == mode, third, Accent))
            {
                _linesideMode = mode;
                // (A fence follows the track or a road.)
                if (mode == LinesideMode.Fence && _linesideAt == LinesideAt.Free)
                    _linesideAt = LinesideAt.Trackside;
            }
        }

        if (_linesideMode == LinesideMode.Wire)
            return;

        Section("Placement");
        foreach (var (at, name) in (ReadOnlySpan<(LinesideAt, string)>)[(LinesideAt.Free, "Free"), (LinesideAt.Trackside, "Trackside"), (LinesideAt.Roadside, "Roadside")])
        {
            if (at != LinesideAt.Free)
                ImGui.SameLine();
            ImGui.BeginDisabled(at == LinesideAt.Free && Fencing);
            if (Segment($"{name}##linesideat", _objectsPlace && _linesideAt == at, third, Accent))
                _linesideAt = at;
            ImGui.EndDisabled();
        }

        // (Lights or utility poles, as the model picked is; the list shows only that kind.)
        Section("Type");
        var poles = _linesideModel?.StartsWith("pole_", StringComparison.OrdinalIgnoreCase) == true;
        var half = new float2((width - S(5f)) * 0.5f, 0f);
        foreach (var (kind, name) in (ReadOnlySpan<(bool, string)>)[(false, "Lights"), (true, "Utility poles")])
        {
            if (kind)
                ImGui.SameLine();
            if (Segment($"{name}##linesidekind", poles == kind, half, Accent) && poles != kind)
                _linesideModel = _linesideModels.FirstOrDefault(m => m.StartsWith(kind ? "pole_" : "light_", StringComparison.OrdinalIgnoreCase));
        }

        var prefix = _linesideModel?.StartsWith("pole_", StringComparison.OrdinalIgnoreCase) == true ? "pole_" : "light_";
        ModelList("Model", "##linesidemodel", [.. _linesideModels.Where(m => m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))],
            ref _linesideModel, width);
        if (_linesideAt != LinesideAt.Free)
        {
            if (_linesideAt == LinesideAt.Trackside)
            {
                Section("Track");
                Slider("##linesideoffset", "Off the track", ref _linesideOffset, 1.5f, 40f, width, "", true, v => Units.Length(v));
            }
            else
            {
                Section("Road");
                Slider("##linesideroadoffset", "Past the road's edge", ref _linesideRoadOffset, 0.3f, 20f, width, "", true, v => Units.Length(v));
            }

            if (Fencing)
            {
                ImGui.Dummy(new float2(0f, S(2f)));
                Slider("##linesidespacing", "Spacing", ref _linesideSpacing, 3f, 300f, width, "", true, v => Units.Length(v));
            }
        }
    }

    // --- Where they'd go (shown only; nothing's kept yet). ---

    /// Where a fence started, if one's being drawn: the way on from there along what it follows, one way or the other (each part, turned
    /// to run the way walked, and how far beside it a light or pole stands), whether that's still there, and the place clicked (for which
    /// side); the lights or poles that would go down this frame (each with the way the track or road goes by it and whether it's on its
    /// left); the structure that would, if one would (where).
    private (Func<bool, IEnumerable<(TrackPart Part, double Beside)>> Walk, Func<bool> Kept, (double X, double Z) Clicked)? _fenceStart;
    private readonly List<((double X, double Z) At, (double X, double Z) Way, bool Left)> _linesideGhost = [];
    private (double X, double Z)? _structureGhost, _freeLinesideGhost;

    /// How near the pointer has to be to track on screen for a light or pole to go by it, pixels.
    private const float LinesidePickPixels = 60f;

    /// Once a frame in 3D with an object tool: placing, where they'd go worked out and a click puts them down; editing, a click selects
    /// one and Delete takes it away.
    private void ObjectsInput(bool over)
    {
        _linesideGhost.Clear();
        _signGhosts.Clear();
        (_structureGhost, _freeLinesideGhost, _buildingGhost) = (null, null, null);
        var objectTool = ObjectTool;
        var placing = objectTool && _world3D && _world.Terrain is not null && _objectsPlace;
        if (!placing || OnLineside || OnSignage)
            _buildingHeld = null;
        if (!placing || !OnLineside || !Fencing)
            _fenceStart = null;
        if (!placing || !OnLineside || _linesideMode != LinesideMode.Wire)
            (_wireFrom, _selectedSpan, _wireTo) = (null, null, null);
        var io = ImGui.GetIO();
        if (objectTool && !placing && _world3D && _world.Terrain is { } edited)
        {
            if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ObjectKept() && _selectedObject is { } doomed)
            {
                BeginChange();
                _world.Track.DeleteObject(doomed);
                EndChange();
                _selectedObject = null;
                Sfx.Back();
            }

            if ((_gizmoHandle != GizmoHandle.None || over && !_fly.Looking) && GizmoInput(io.MousePos, edited.Source, _viewport.Min, _viewport.Max - _viewport.Min))
                return;
            if (over && !_fly.Looking && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                ClearSelection();
                _selectedObject = ObjectUnderPointer(io.MousePos, edited.Source, _viewport.Min, _viewport.Max - _viewport.Min, OfTool);
            }

            return;
        }

        if (!placing)
            return;
        if (OnLineside && _linesideMode == LinesideMode.Wire)
        {
            WireInput(over, io.MousePos);
            return;
        }

        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) && _fenceStart is not null)
        {
            _fenceStart = null;
            Sfx.Back();
        }

        if (!over || _fly.Looking || _pointerGround is not { } ground)
            return;
        var source = _world.Terrain!.Source;
        var p = source.ToRoute(ground.X, ground.Z);
        var clicked = PlaceClicked();
        // (Lights / Utility: an OpenStreetMap pole or lamp's marker under the pointer placed at.)
        if (OnLineside && _fenceStart is null && UtilityInput(p, ground, source, clicked))
            return;
        if (OnSignage && _signAt == SignAt.Trackside)
        {
            SignTracksideInput(p, ground, source, clicked);
            return;
        }

        // (A sign beside the road nearest, in line with it.)
        if (OnSignage && _signAt == SignAt.Roadside)
        {
            if (Roadside(p, source) is not { } spot)
                return;
            _structureGhost = (spot.X, spot.Z);
            if (clicked && _signModel is { } sign)
            {
                var (wx, wz) = source.FromRoute((spot.X, spot.Z));
                BeginChange();
                _selectedObject = _world.Track.PlaceObject(new RouteObject
                {
                    Kind = ObjectKind.Sign, Model = sign, X = spot.X, Y = source.HeightAt(wx, wz), Z = spot.Z, Heading = spot.Heading,
                });
                EndChange();
            }

            return;
        }

        if (!OnLineside && !OnSignage)
        {
            BuildingInput(p, source, clicked);
            return;
        }

        // (Anywhere: a sign (facing the camera), or a light or pole set free.)
        if (OnSignage || _linesideAt == LinesideAt.Free)
        {
            if (OnSignage)
                _structureGhost = p;
            else
                _freeLinesideGhost = p;
            if (clicked && (OnSignage ? _signModel : _linesideModel) is { } model)
            {
                var camera = source.ToRoute(_camera.X, _camera.Z);
                var heading = OnSignage ? TrackNetwork.BearingOf(Unit((camera.X - p.X, camera.Z - p.Z))) : 0.0;
                BeginChange();
                _selectedObject = _world.Track.PlaceObject(new RouteObject
                {
                    Kind = OnSignage ? ObjectKind.Sign : IsLight(model) ? ObjectKind.Light : ObjectKind.Pole, Model = model,
                    X = p.X, Y = OnSignage ? source.HeightAt(ground.X, ground.Z) : HeightAt(source)(p.X, p.Z), Z = p.Z, Heading = heading,
                });
                EndChange();
            }

            return;
        }

        if (_fenceStart is { } start && start.Kept())
        {
            FenceGhost(start.Walk, start.Clicked, p);
            if (clicked)
            {
                PlaceLineside(source);
                _fenceStart = null;
            }

            return;
        }

        if (_linesideAt == LinesideAt.Roadside)
        {
            RoadsideInput(p, source, clicked);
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
        if (Fencing)
            _fenceStart = (forward => TrackNetwork.Walk(segment, t, forward).Select(w => (w.Part, (double)_linesideOffset)),
                () => _world.Track.Segments.ContainsKey(segment.Id), p);
        else
            PlaceLineside(source);
    }

    /// Placing by the road: one beside the road nearest (RoadBeside), so far past its paved edge, put down at a click; fencing, a fence
    /// started from a click by a laid road (it follows that road on).
    private void RoadsideInput((double X, double Z) p, TerrainSource source, bool clicked)
    {
        if (Fencing)
        {
            if (LaidRoadAt(p, SignRoadReach) is not ({ } piece, var t))
                return;
            var section = piece.Section;
            var (foot, way) = (piece.Part.At(t), piece.Part.DirectionAt(t));
            var left = JunctionGeometry.LeftOf(way);
            var onLeft = (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0.0;
            _linesideGhost.Add((Beside(foot, way, onLeft, section.Full + _linesideRoadOffset), way, onLeft));
            if (clicked)
                _fenceStart = (forward => RoadNetwork.Walk(piece, t, forward).Select(w => (w.Part, w.Segment.Section.Full + _linesideRoadOffset)),
                    () => _world.Roads.Segments.ContainsKey(piece.Id), p);
            return;
        }

        if (RoadBeside(p, source) is not { } road)
            return;
        _linesideGhost.Add((Beside(road.At, road.Way, road.Left, road.Half + _linesideRoadOffset), road.Way, road.Left));
        if (clicked)
            PlaceLineside(source);
    }

    /// The lights or poles where they'd go by the track or road put down, as one change.
    private void PlaceLineside(TerrainSource source)
    {
        if (_linesideGhost.Count == 0 || _linesideModel is not { } model)
            return;
        var kind = IsLight(model) ? ObjectKind.Light : ObjectKind.Pole;
        var wired = kind == ObjectKind.Pole && Fencing;
        BeginChange();
        RouteObject? last = null;
        for (var k = 0; k < _linesideGhost.Count; k++)
        {
            var (at, way, onLeft) = _linesideGhost[k];
            // (A wired fence's first or last pole where one of its kind already stands is that one: the line carries on from it.)
            var pole = wired && (k == 0 || k == _linesideGhost.Count - 1) ? PoleNear(at, model) : null;
            // (By the track, it keeps its offset (it follows the track); by a road, none.)
            pole ??= _world.Track.PlaceObject(new RouteObject
            {
                Kind = kind, Model = model, X = at.X, Y = HeightAt(source)(at.X, at.Z), Z = at.Z,
                Heading = TrackNetwork.FacingBy(kind, model, 0.0, way, onLeft), Offset = _linesideAt == LinesideAt.Trackside ? _linesideOffset : 0.0,
            });
            if (wired && last is not null && _world.Track.CanWire(last, pole))
                _world.Track.Wire(last, pole);
            last = pole;
            _selectedObject = pole;
        }

        EndChange();
        if (_linesideGhost.Count > 1)
            _selectedObject = null;
    }

    /// How near a fence's end has to come to a pole for it to carry on from it, metres.
    private const double CarryOnReach = 4.0;

    /// A pole of a model standing near a place, as it is now, if there's one on screen.
    private RouteObject? PoleNear((double X, double Z) at, string model) =>
        _visibleObjects.Where(o => o.Kind == ObjectKind.Pole && o.Model.Equals(model, StringComparison.OrdinalIgnoreCase))
            .Select(o => (Pole: o, Distance: Math.Sqrt((o.X - at.X) * (o.X - at.X) + (o.Z - at.Z) * (o.Z - at.Z))))
            .Where(p => p.Distance < CarryOnReach && _world.Track.Objects.TryGetValue(p.Pole.Id, out var now) && ReferenceEquals(now, p.Pole))
            .OrderBy(p => p.Distance).Select(p => p.Pole).FirstOrDefault();

    // --- Wiring. ---

    /// The pole the wiring's on from, if it is; the span selected (its two poles' ids), if one is; the pole under the pointer it'd be
    /// wired to, or none.
    private int? _wireFrom;
    private (int A, int B)? _selectedSpan;
    private RouteObject? _wireTo;

    /// How near the pointer has to be to a span on screen to pick it, pixels.
    private const float SpanPickPixels = 8f;

    /// Wiring, once a frame: a click on a pole starts from it, or strings a span to it from the pole before (if it's not wired to it
    /// already) and carries on from it; a click on a span selects it; anywhere else lets the wiring go. Delete or
    /// Backspace takes down the span selected, or lets the wiring go.
    private void WireInput(bool over, float2 mouse)
    {
        _wireTo = null;
        if (_wireFrom is { } fromId && !_world.Track.Objects.ContainsKey(fromId))
            _wireFrom = null;
        if (_selectedSpan is { } kept && !SpanStands(kept))
            _selectedSpan = null;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)))
        {
            if (_selectedSpan is { } doomed && _world.Track.Objects.TryGetValue(doomed.A, out var a) && _world.Track.Objects.TryGetValue(doomed.B, out var b))
            {
                BeginChange();
                _world.Track.Unwire(a, b);
                EndChange();
                _selectedSpan = null;
                Sfx.Back();
            }
            else
                _wireFrom = null;
        }

        if (!over || _fly.Looking || _world.Terrain is not { } terrain)
            return;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        var pole = ObjectUnderPointer(mouse, terrain.Source, origin, size, o => o.Kind == ObjectKind.Pole);
        if (pole is not null && _wireFrom is { } from && from != pole.Id)
            _wireTo = pole;
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;

        _selectedSpan = null;
        if (pole is null)
        {
            _wireFrom = null;
            _selectedSpan = SpanUnderPointer(mouse, terrain.Source, origin, size);
            return;
        }

        if (_wireFrom is { } start && _world.Track.Objects.TryGetValue(start, out var first) && _world.Track.CanWire(first, pole))
        {
            BeginChange();
            _world.Track.Wire(first, pole);
            EndChange();
        }

        // (On from the pole clicked: clicked again, the wiring's let go.)
        _wireFrom = _wireFrom == pole.Id ? null : pole.Id;
    }

    /// Whether a span's still strung.
    private bool SpanStands((int A, int B) span) =>
        _world.Track.Objects.TryGetValue(span.A, out var a) && _world.Track.Objects.TryGetValue(span.B, out var b) && TrackNetwork.Wired(a, b);

    /// Where a pole's wires are on the whole, in the world.
    private (double X, double Y, double Z) WireTop(TerrainSource source, RouteObject pole)
    {
        var foot = Ground(source, (pole.X, pole.Z));
        return (foot.X, foot.Y + (_world.Renderer?.Objects.WireHeight(pole.Model) ?? 0f), foot.Z);
    }

    /// The spans of the poles on screen: each pole that keeps one, the pole at its other end.
    private IEnumerable<(RouteObject Keeper, RouteObject Other)> VisibleSpans()
    {
        foreach (var o in _visibleObjects)
            foreach (var id in o.Wires)
                if (_world.Track.Objects.TryGetValue(id, out var other))
                    yield return (o, other);
    }

    /// The span under the pointer (its two poles' ids): the line between where their wires are, within reach on screen.
    private (int A, int B)? SpanUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        (int, int)? best = null;
        var nearest = S(SpanPickPixels);
        foreach (var (keeper, other) in VisibleSpans())
        {
            if (Project(WireTop(source, keeper), origin, size) is not { } a || Project(WireTop(source, other), origin, size) is not { } b)
                continue;
            var ab = b - a;
            var t = Math.Clamp(((mouse.X - a.X) * ab.X + (mouse.Y - a.Y) * ab.Y) / MathF.Max(ab.X * ab.X + ab.Y * ab.Y, 1e-6f), 0f, 1f);
            var (dx, dy) = (mouse.X - (a.X + ab.X * t), mouse.Y - (a.Y + ab.Y * t));
            var distance = MathF.Sqrt(dx * dx + dy * dy);
            if (distance < nearest)
                (best, nearest) = ((keeper.Id, other.Id), distance);
        }

        return best;
    }

    /// The wiring over the world: the span selected in the accent, the pole the wiring's on from ringed in it, and the span it'd string
    /// to the pole under the pointer (or toward the pointer), faint.
    private void DrawWiring(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_selectedSpan is { } span && _world.Track.Objects.TryGetValue(span.A, out var a) && _world.Track.Objects.TryGetValue(span.B, out var b)
            && Project(WireTop(source, a), origin, size) is { } pa && Project(WireTop(source, b), origin, size) is { } pb)
        {
            draw.AddLine(pa, pb, Rgba.Hex(0x101114, 0.6f), S(5f));
            draw.AddLine(pa, pb, Accent, S(2.5f));
        }

        if (_wireFrom is not { } fromId || !_world.Track.Objects.TryGetValue(fromId, out var from))
            return;
        Lineside(draw, source, (from.X, from.Z), true, origin, size);
        if (Project(WireTop(source, from), origin, size) is not { } start)
            return;
        float2? end = _wireTo is { } to ? Project(WireTop(source, to), origin, size)
            : _pointerGround is not null ? ImGui.GetIO().MousePos : null;
        if (end is { } e)
            draw.AddLine(start, e, _wireTo is { } target && _world.Track.CanWire(from, target) ? Rgba.White.WithAlpha(0.8f) : Rgba.White.WithAlpha(0.35f), S(2f));
    }

    /// The object of those wanted under the pointer: its foot (its dot and ring) within reach on screen.
    private RouteObject? ObjectUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size, Func<RouteObject, bool> wanted)
    {
        RouteObject? best = null;
        var nearest = S(EndPickPixels);
        foreach (var routeObject in _visibleObjects.Where(wanted))
        {
            if (Project(Ground(source, (routeObject.X, routeObject.Z)), origin, size) is not { } foot)
                continue;
            var (dx, dy) = (mouse.X - foot.X, mouse.Y - foot.Y);
            var distance = MathF.Sqrt(dx * dx + dy * dy);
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

    /// A fence from where it started along what it follows (walk: the way on, one way or the other), whichever way gets nearer the
    /// pointer, as far as beside it: one every spacing, on the side it was started on, each as far beside it as the walk says there.
    private void FenceGhost(Func<bool, IEnumerable<(TrackPart Part, double Beside)>> walk, (double X, double Z) clicked, (double X, double Z) p)
    {
        (bool Forward, double Length, double Distance) best = (true, 0.0, double.MaxValue);
        foreach (var forward in (ReadOnlySpan<bool>)[true, false])
        {
            var walked = 0.0;
            foreach (var (part, _) in walk(forward))
            {
                var distance = part.DistanceTo(p);
                if (distance < best.Distance)
                    best = (forward, walked + part.NearestShare(p) * part.Length, distance);
                walked += part.Length;
                if (walked > 20000.0)
                    break;
            }
        }

        var onLeft = false;
        var count = Math.Min((int)(best.Length / Math.Max(_linesideSpacing, 1f)), 2000);
        var (k, walkedTo, started) = (0, 0.0, false);
        foreach (var (part, beside) in walk(best.Forward))
        {
            if (!started)
            {
                // (Which side: where it was clicked, against the way it's walked from there.)
                var (first, left) = (part.At(0.0), JunctionGeometry.LeftOf(part.DirectionAt(0.0)));
                onLeft = (clicked.X - first.X) * left.X + (clicked.Z - first.Z) * left.Z >= 0.0;
                started = true;
            }

            for (; k <= count && k * _linesideSpacing <= walkedTo + part.Length + 1e-6; k++)
            {
                var t = Math.Clamp((k * _linesideSpacing - walkedTo) / Math.Max(part.Length, 1e-9), 0.0, 1.0);
                var way = part.DirectionAt(t);
                _linesideGhost.Add((Beside(part.At(t), way, onLeft, beside), way, onLeft));
            }

            walkedTo += part.Length;
            if (k > count)
                break;
        }
    }

    /// Every object on screen as it'd be placed (the one selected in the accent), and where new ones would go, faint.
    private void DrawObjects(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (OnSignage)
            DrawFraMileposts(draw, source, origin, size);
        var selected = ObjectKept() ? _selectedObject : null;
        foreach (var listed in _visibleObjects.Where(OfTool))
        {
            var o = ReferenceEquals(listed, _gizmoFrom) && _gizmoTo is { } dragged ? dragged : listed;
            var picked = ReferenceEquals(listed, selected);
            // (Each picked by its ring, blue, white selected; the selected building's footprint round it too.)
            if (picked && o.Kind == ObjectKind.Structure && FootprintOf(o.Whole) is { } footprint)
                Footprint(draw, source, (o.X, o.Z), o.Heading, footprint, Rgba.White, origin, size);
            Lineside(draw, source, (o.X, o.Z), picked, origin, size);
        }

        var faint = NodeColor.WithAlpha(0.6f);
        foreach (var (at, _, _) in _linesideGhost)
            Lineside(draw, source, at, false, origin, size, 0.6f);
        if (_freeLinesideGhost is { } free)
            Lineside(draw, source, free, false, origin, size, 0.6f);

        if (_structureGhost is { } here)
            Lineside(draw, source, here, false, origin, size, 0.6f);
        foreach (var sign in _signGhosts)
            Lineside(draw, source, (sign.X, sign.Z), false, origin, size, 0.6f);
        if (_buildingGhost is { } ghost)
        {
            Footprint(draw, source, ghost.At, ghost.Heading, ghost.Footprint, faint, origin, size);
            Lineside(draw, source, ghost.At, false, origin, size, 0.6f);
            // (Its own tracks, a ring at each end that isn't closed, filled where it'd be joined.)
            var front = TrackNetwork.WayOf(ghost.Heading);
            foreach (var track in BuildingTracks)
            {
                var parts = track.At(ghost.At, front);
                var (a, b) = (parts[0].From, parts[^1].To);
                foreach (var part in parts)
                    DrawPart(draw, source, part, origin, size, faint, S(2f));
                foreach (var (p, closed) in (ReadOnlySpan<((double X, double Z), bool)>)[(a, track.Closed0 || track.Inner0), (b, track.Closed1 || track.Inner1)])
                    if (!closed && Project(Ground(source, p), origin, size) is { } ring)
                        RingDot(draw, ring, false, ghost.End is { } to && Math.Abs(to.X - p.X) + Math.Abs(to.Z - p.Z) < 0.1);
            }
        }
        DrawWiring(draw, source, origin, size);
        DrawObjectGizmo(draw, source, origin, size);
    }

    /// How far from the camera the FRA's mileposts are shown in the Signage tool (metres), and their colour.
    private const double FraReach = 3000.0;
    private static readonly Rgba FraColour = Rgba.Hex(0xF07A1A);

    /// How near the pointer has to be to one of the FRA's mileposts on screen to place a milepost sign at it (pixels), and how far from
    /// it the track it goes beside may be (metres: its place is where it was surveyed, near the track, not on it).
    private const float FraPickPixels = 14f;
    private const double FraSnap = 40.0;

    /// The FRA's mileposts (FraMileposts) in the downloaded tiles near the camera, each with where it is on screen.
    private IEnumerable<(FraMileposts.Post Post, float2 At)> FraMilepostsShown(TerrainSource source, float2 origin, float2 size)
    {
        var camera = source.ToRoute(_camera.X, _camera.Z);
        var middle = Tiles.Under(camera);
        var tiles = (int)Math.Ceiling(FraReach / Tiles.Size);
        for (var dj = -tiles; dj <= tiles; dj++)
            for (var di = -tiles; di <= tiles; di++)
            {
                var tile = new Tile(middle.I + di, middle.J + dj);
                if (!_downloaded.ContainsKey(tile))
                    continue;
                foreach (var post in FraMileposts.In(tile))
                {
                    var (dx, dz) = (post.X - camera.X, post.Z - camera.Z);
                    if (dx * dx + dz * dz <= FraReach * FraReach && Project(Ground(source, (post.X, post.Z)), origin, size) is { } at)
                        yield return (post, at);
                }
            }
    }

    /// The FRA milepost the pointer's on (the nearest on screen within FraPickPixels), if it's on one.
    private FraMileposts.Post? FraMilepostUnder(float2 pointer, TerrainSource source)
    {
        var pick = S(FraPickPixels);
        FraMileposts.Post? found = null;
        var best = pick * pick;
        foreach (var (post, at) in FraMilepostsShown(source, _viewport.Min, _viewport.Max - _viewport.Min))
        {
            var d = at - pointer;
            if (d.X * d.X + d.Y * d.Y < best)
                (found, best) = (post, d.X * d.X + d.Y * d.Y);
        }

        return found;
    }

    /// The FRA's mileposts in the downloaded tiles near the camera, where each is on the ground: an orange dot, its railroad and number
    /// by it.
    private void DrawFraMileposts(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var shadow = Rgba.Hex(0x101114, 0.75f);
        foreach (var (post, at) in FraMilepostsShown(source, origin, size))
        {
            draw.AddCircleFilled(at, S(6f), shadow);
            draw.AddCircleFilled(at, S(4.5f), FraColour);
            var label = post.Railroad.Length > 0 ? $"{post.Railroad} MP {post.Number}" : $"MP {post.Number}";
            var place = at + new float2(S(9f), -ImGui.GetTextLineHeight() * 0.5f);
            draw.AddText(place + new float2(S(1f), S(1f)), shadow, label);
            draw.AddText(place, FraColour, label);
        }
    }

    /// An object's foot: a dot in a ring on the ground (RingDot: blue, white picked; its model's drawn in the world), to pick it by.
    private void Lineside(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, bool picked, float2 origin, float2 size, float alpha = 1f)
    {
        if (Project(Ground(source, at), origin, size) is { } foot)
            RingDot(draw, foot, picked, true, alpha);
    }

    /// A building's footprint (in its own axes: x across, z its front's way) where it stands, its front facing the way given (a bearing),
    /// with a tick out of the middle of its front.
    private void Footprint(ImDrawListPtr draw, TerrainSource source, (double X, double Z) here, double heading,
        (double MinX, double MinZ, double MaxX, double MaxZ) footprint, Rgba color, float2 origin, float2 size)
    {
        var front = TrackNetwork.WayOf(heading);
        var across = (X: front.Z, Z: -front.X);
        (double X, double Z) Corner(double x, double z) => (here.X + across.X * x + front.X * z, here.Z + across.Z * x + front.Z * z);
        var (x0, z0, x1, z1) = footprint;
        var corners = new[] { Corner(x0, z0), Corner(x1, z0), Corner(x1, z1), Corner(x0, z1) }.Select(c => Project(Ground(source, c), origin, size)).ToArray();
        if (corners.Any(c => c is null))
            return;
        for (var k = 0; k < 4; k++)
            draw.AddLine(corners[k]!.Value, corners[(k + 1) % 4]!.Value, color, S(2f));
        var middle = (x0 + x1) * 0.5;
        if (Project(Ground(source, Corner(middle, z1)), origin, size) is { } face && Project(Ground(source, Corner(middle, z1 + 3.0)), origin, size) is { } tick)
            draw.AddLine(face, tick, color, S(2f));
    }

    /// A railway sign's text in the Inspector: a box for each of its lines (a milepost's prefix and number), each set as typed as one
    /// change; and by the track, a button setting it from the track's speed limit (a speed sign) or name (a track sign).
    private void SignTextRows(RouteObject sign, int count, float width)
    {
        Heading("Text");
        var lines = sign.Text.Split('\n');
        for (var k = 0; k < count; k++)
        {
            if (count > 1)
                ImGui.TextColored(TextDim.Float4, sign.Model == SignMeshes.Milepost ? k == 0 ? "Prefix" : "Number" : $"Line {k + 1}");
            if (TextBox($"sign{sign.Id}.{k}", k < lines.Length ? lines[k] : "", width) is { } typed)
            {
                var all = Enumerable.Range(0, count).Select(i => i == k ? typed : i < lines.Length ? lines[i] : "").ToArray();
                SetSignText(sign, string.Join('\n', all).TrimEnd('\n'));
                return;
            }
        }

        var segment = _world.Track.TrackBeside(sign)?.Segment;
        var fromTrack = sign.Model switch
        {
            SignMeshes.SpeedSign => segment?.SpeedLimit?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            SignMeshes.TrackSign => segment?.Name,
            _ => null,
        };
        if (fromTrack is { } text && text != sign.Text && Press($"Use the track's ({text})##signfromtrack", new float2(width, 0f)))
            SetSignText(sign, text);
    }

    /// A sign's text set, as one change (the sign selected still).
    private void SetSignText(RouteObject sign, string text)
    {
        if (text == sign.Text)
            return;
        var changed = sign with { Text = text };
        BeginChange();
        _world.Track.Replace(sign, changed);
        EndChange();
        _selectedObject = changed;
    }

    /// An object's kind as the Inspector names it.
    private static string KindName(RouteObject o) => o.Kind switch
    {
        ObjectKind.SignalBridge => "Signal bridge",
        ObjectKind.SignalHouse when o.Model == TrackNetwork.PropaneTank => "Propane tank",
        ObjectKind.SignalHouse => "Signal house",
        ObjectKind.WorkSign => "Men at work sign",
        _ => o.Kind.ToString(),
    };

    /// The object selected, in the Inspector: its model and kind; its placement (and, trackside, how far off the track) and rotation;
    /// where it is.
    private void InspectObject(RouteObject routeObject, float width)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var kind = KindName(routeObject);
        Title(ObjectName(routeObject), kind);
        Heading("Details");
        var rows = new List<(string, string)> { ("Kind", kind), ("Model", routeObject.Model) };
        if (routeObject.Kind == ObjectKind.SignalBridge)
            rows.Add(("Span", Units.Length(routeObject.Span)));
        else if (routeObject.Kind is not (ObjectKind.Derail or ObjectKind.WorkSign))
            rows.Add(("Placement", routeObject.ByTrack ? "Trackside" : "Free"));
        if (routeObject.ByTrack)
            rows.Add(("Off the track", Units.Length(routeObject.Offset)));
        rows.Add(("Rotation", string.Create(c, $"{routeObject.Heading:0.0}°")));
        if (_world.Track.TrackOf(routeObject).Count > 0)
            rows.Add(("Track", _world.Track.IsJoined(routeObject) ? "Connected" : "Not connected"));
        Rows("##object", [.. rows], width);
        if (routeObject.Kind == ObjectKind.Derail)
            DerailRows(routeObject, width);
        if (routeObject.Kind == ObjectKind.WorkSign)
            WorkSignRows(routeObject, width);
        if (routeObject.Kind == ObjectKind.Sign && SignMeshes.LinesOf(routeObject.Model) is var count and > 0)
            SignTextRows(routeObject, count, width);
        if (routeObject.Kind == ObjectKind.SignalHouse && routeObject.Model != TrackNetwork.PropaneTank)
        {
            var model = routeObject.Model;
            if (KindRow("Model", "##housemodel", TrackNetwork.HouseModels, ref model, width))
            {
                var changed = routeObject with { Model = model };
                BeginChange();
                _world.Track.Replace(routeObject, changed);
                EndChange();
                _selectedObject = changed;
            }

            // (A propane tank behind it, an object of its own: selected once it's down, to move or turn.)
            ImGui.Dummy(new float2(0f, S(2f)));
            if (Press("Add propane tank##housepropane", new float2(width, 0f)) && _world.Terrain is { } terrain)
            {
                var (at, heading) = TrackNetwork.PropaneAt(routeObject);
                BeginChange();
                var tank = _world.Track.PlaceObject(new RouteObject
                {
                    Kind = ObjectKind.SignalHouse, Model = TrackNetwork.PropaneTank, X = at.X, Y = HeightAt(terrain.Source)(at.X, at.Z), Z = at.Z,
                    Heading = heading,
                });
                EndChange();
                ClearSelection();
                _selectedObject = tank;
            }
        }
        if (routeObject.Kind == ObjectKind.SignalBridge)
        {
            // (Its catwalk to its other side.)
            ImGui.Dummy(new float2(0f, S(2f)));
            if (Press("Turn round##turnbridge", new float2(width, 0f)))
            {
                var turned = TurnedRound(routeObject);
                BeginChange();
                _world.Track.Replace(routeObject, turned);
                EndChange();
                _selectedObject = turned;
            }
        }
        if (routeObject.Kind == ObjectKind.Crossing && CrossingKept())
        {
            Heading("Edit");
            CrossingSettings(routeObject, width);
        }

        if (routeObject.Kind == ObjectKind.Structure)
        {
            OptionRows(routeObject, width);
            BuildingTurnRows(routeObject, width);
        }

        Location((routeObject.X, routeObject.Z), routeObject.Y, width);
    }
}
