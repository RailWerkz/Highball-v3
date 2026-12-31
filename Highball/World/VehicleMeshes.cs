using System.Numerics;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Highball.Sim;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Where a part of a vehicle is this frame (the route's metres: x east, y up, z south) and how it's turned (its model's +z its front,
/// +y up).
public readonly record struct PartPose((double X, double Y, double Z) At, Quaternion Turn);

/// A vehicle as it's to be drawn this frame: its model (a .glb: its Body, and its own Truck_Front and Truck_Rear where Trucks is none),
/// its materials left out, the shared freight trucks' model it rides on (if it does), where its body, trucks and couplers are, how far
/// each truck's axles have turned (radians), and how much further its weight presses a shared truck's springs than as modelled (metres:
/// its bolster and its springs' tops ride down by it; its body's put down by it already).
/// Key: which vehicle it is, the same from frame to frame (where its parts were last frame are kept by it, for temporal anti-aliasing).
/// Vehicle: its kind's id (VehicleDef.Id: its lamps lit as Settings.LocoLamps has that kind's).
/// Engine: a locomotive's diesel, as its exhaust takes it (none for a car). Number: its road number as its number faces show it (NumberOf).
/// Readings: a locomotive's, as its gauges show them (CabReadings, by Reading; none, each nought).
/// Snow: leading its train through snow, how deep it is ahead (metres) and how fast it's going along its own length (metres a second, +
/// its front first), for the spray it throws (Exhaust.Spray).
/// FrontDevice, RearDevice: what's hung on its own front and rear couplers. OpenCoupler: the coupler's model with its knuckle open, drawn
/// at its own front or rear where FrontOpen or RearOpen (none: Coupler at both).
/// Length: over its pulling faces (metres), for where its air hoses hang (none, 0). FrontHose, RearHose: the hose each end's is joined to (its
/// vehicle's key, and whether it's that one's rear one), parted none. Loads: what it's seen carrying (none, nothing).
/// Traction: a locomotive's wheels (TrainPoses.TractionOf): how much they're spinning (0 to 1, as its cab shows it), how much of them
/// it's sanding (LocoSystems.Sanded: 0 none, under 1 its lead truck's alone, 1 every truck), the way its motors drive them along its model (+1, -1, or 0), and how fast they turn past rolling (radians a second).
/// Parts: a road vehicle's with options, what it's drawn from (PartModels), each about its body's origin, in place of its model.
public sealed record VehiclePose(long Key, string Vehicle, string Model, string[] Hide, string? Trucks, string Coupler, PartPose Body, PartPose FrontTruck, PartPose RearTruck,
    double FrontSpin, double RearSpin, PartPose FrontCoupler, PartPose RearCoupler, double Sag, VehicleLights Lights = default, VehicleEngine? Engine = null,
    float2 Number = default, float[]? Readings = null, float2 Snow = default, EndDevice FrontDevice = EndDevice.None, EndDevice RearDevice = EndDevice.None,
    float Length = 0f, (long Vehicle, bool Rear)? FrontHose = null, (long Vehicle, bool Rear)? RearHose = null, IReadOnlyList<LoadPiece>? Loads = null,
    float4 Traction = default, string? OpenCoupler = null, bool FrontOpen = false, bool RearOpen = false, IReadOnlyList<ModelKinds.Part>? Parts = null)
{
    /// The coupler model drawn at its own rear or front: its knuckle open there (OpenCoupler), else shut.
    public string CouplerAt(bool rear) => OpenCoupler is { } open && (rear ? RearOpen : FrontOpen) ? open : Coupler;

    /// The most digits a number face shows (vehicle_number.glsl's NumberCells).
    public const int MostDigits = 5;

    /// A road number as number faces show it: how many digits it has, and the digits as a whole number (its digits alone, the first
    /// MostDigits of them; none, nought).
    public static float2 NumberOf(string roadNumber)
    {
        var digits = new string([.. roadNumber.Where(char.IsAsciiDigit).Take(MostDigits)]);
        return digits.Length == 0 ? default : new float2(digits.Length, float.Parse(digits, System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// A locomotive's diesel as its exhaust shows it: how fast it's turning (0 idle to 1, notch 8), how much of the load it's been asked
/// for it's carrying (0 to 1: its traction's built up so far), and how far the fuel's ahead of its turbocharger's air (a share of full:
/// LocoSystems.Fuelling less Boost), which smokes black.
public readonly record struct VehicleEngine(float Revs, float Load, float Rich);

/// What's pushed for a vehicle part as it's drawn: where its origin is from the camera (w how much of its height it keeps), its turn,
/// its lenses' glow (VehicleMeshes.Glow), where its origin was last frame from where it is now and how it was turned then (for
/// temporal anti-aliasing: MotionVectors), and, its number faces', its road number (VehiclePose.Number: vehicle_number.glsl); and, a cab
/// display's screen's, how much it's lit from within (1; else 0); and, a gauge's digit's, its glyph on its strip plus one (Gauges.Glyph:
/// vehicle_number.glsl; else 0); and the snow on its vehicle (VehicleMeshes.SnowOf: the way it's been plowing, as long as how packed with
/// snow its front is, and how deep the snow on its roof is, metres).
public readonly record struct PartPush(float4 Offset, Quaternion Turn, float2 Glow, float3 Moved, Quaternion Before, float2 Number, float Screen = 0f, float Glyph = 0f,
    float4 Snow = default);

/// How a vehicle's lamps are lit (its model's own ends: 0 off to 1 bright): its headlight at its front and at its rear, and its ditch
/// lights (at its front), each side's (Left its model's -x, Right its +x: apart while they flash).
public readonly record struct VehicleLights(float Front, float Rear, float Left, float Right)
{
    public bool Any => Front > 0f || Rear > 0f || Left > 0f || Right > 0f;
}

/// The rail vehicles drawn: each vehicle's parts (its body, its two trucks, a shared truck's frame and axles, its couplers), each a mesh
/// for each of its materials about its own origin, put and turned where it is this frame (vehicle.vert), lit with its material's maps
/// (vehicle.frag: colour, normal, occlusion, roughness and metalness), and into the sun's shadows with what moves; its glass drawn after
/// everything else, seen through (vehicle_glass.frag; it casts shadow as the rest does). A material's maps are its texture set's (Textures/<its
/// colour image's name>/<size>/, beside its model's LOD0: Tools/Vehicles/texture_sets.py), at the Vehicle textures size (or the
/// biggest it has under it), block-compressed (and kept so: ModelTextures.Compressed); with none, its model's own colour, and its
/// roughness and metalness as its material says, flat. A model's read the first time it's wanted, in the background (its files read,
/// its maps compressed or read from where they're kept), then made a piece at a time, no more uploaded in a frame than UploadBudget;
/// a train's drawn once every model of every one of its vehicles is made, so it comes in whole. All read again at another size when
/// the setting's changed.
public sealed partial class VehicleMeshes(PartModels parts) : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 3000f;

    /// A part's mesh for one of its materials, the material's maps, and whether it's glass, a lamp's lens (it glows as its lamp's lit),
    /// a number face (its material's named Number...: it shows its vehicle's road number, and casts no shadow), or a cab display's
    /// screen (its material's named ..._Screen: lit from within); a live screen's (..._Live_Screen) maps with its live image for its
    /// colour too, shown in the cab ridden in once it's drawn; and how far its farthest vertex lies from its part's origin (metres).
    private readonly record struct Piece(TextureBinding Maps, Mesh Mesh, bool Glass, bool Lens, bool Number, bool Screen, Detail Detail, TextureBinding? LiveMaps = null,
        LiveScreen? Live = null, float Reach = 0f)
    {
        /// Drawn at its coarsest level whose error looks under a pixel (pixel: the angle one takes up, radians) as near as it may come
        /// (distance: its part's origin's, metres; less its reach: a body's nose is metres nearer than its middle).
        public void Draw(CommandBuffer cmd, float distance, float pixel)
        {
            var (levels, errors) = (Detail.Levels, Detail.Errors);
            var level = levels.Length - 1;
            var near = MathF.Max(distance - Reach, NearestDetail);
            while (level > 0 && errors[level] > pixel * near)
                level--;
            Mesh.DrawRange(cmd, levels[level].First, levels[level].Count);
        }

        /// Drawn whole.
        public void Draw(CommandBuffer cmd) => Mesh.DrawRange(cmd, Detail.Levels[0].First, Detail.Levels[0].Count);
    }

    /// The angle a pixel takes up as the camera sees now (radians: its field of view over the screen's height, so zoomed in, finer), set
    /// each frame (WorldRenderer.Render).
    public float PixelAngle { get; set; } = 0.001f;

    /// The nearest a piece is taken to be for its level of detail (metres: one the camera's within).
    private const float NearestDetail = 0.5f;

    /// How much coarser the sun's shadows may be drawn.
    private const float ShadowSlack = 4f;

    /// What one of a model's lamps is: a headlight, or a ditch light.
    private enum LampKind { Headlight, Ditch }

    /// A model read: each part's pieces, by name, where each part's origin is in the whole model, how tall its springs stand (a shared
    /// truck's: over their node, at their foot), its lamps (its nodes named for them: where each is, and whether it's at its front), and
    /// its exhaust stacks' mouths (its nodes named Exhaust), and its own trucks' wheelsets (each its part, whether it's under its front
    /// truck, and where its axle is from that truck's origin).
    private sealed class Kit
    {
        public readonly Dictionary<string, List<Piece>> Parts = [];
        public Dictionary<string, float3> Origins = [];
        public float SpringHeight;
        public List<(LampKind Kind, float3 At)> Lamps = [];
        public List<float3> Stacks = [];
        public List<(string Part, bool Front, float3 At)> Wheelsets = [];
        public Gauges? Gauges;
        /// Its controls worked by hand (a cab's), and each one's triangles as its node has them (about its pivot, at rest), to point at.
        public Controls? Controls;
        public Dictionary<string, (float3[] Positions, uint[] Indices)> Hits = [];
        /// Its parts that open (a locomotive's doors, windows, visors and mirrors), their triangles in Hits too; and its Body's
        /// triangles near them (not its glass: about its body's origin), which hide one behind them from a click.
        public Opens? Opens;
        public (float3[] Positions, uint[] Indices) Walls = ([], []);
        /// Its Body's glass (about its body's origin), every corner of it.
        public List<float3> Glass = [];
        /// The highest of its Body (about its body's origin): a cab's ceiling, which its box inside is taken up to.
        public float? BodyTop;

        /// Inside its windows: the box round its Body's glass in the upper half of its body (about its body's origin), taken down to below
        /// its floor; none without glass. (Not the lamps' lenses low on its front, glass too, which would take it down past its frame to
        /// the track.)
        public (float3 Min, float3 Max)? Inside
        {
            get
            {
                if (Glass.Count == 0)
                    return null;
                if (_inside is { } known && _insideOf == (Glass.Count, BodyTop))
                    return known;
                var upper = (BodyTop ?? 0f) * 0.5f;
                var windows = Glass.Any(p => p.Y >= upper) ? Glass.Where(p => p.Y >= upper) : Glass;
                var (low, high) = (windows.First(), windows.First());
                foreach (var p in windows)
                    (low, high) = (float3.Min(low, p), float3.Max(high, p));
                (_inside, _insideOf) = ((low, high), (Glass.Count, BodyTop));
                return _inside;
            }
        }

        private (float3 Min, float3 Max)? _inside;
        private (int, float?) _insideOf;
        /// Its body's outline (about its body's origin): half its width and its top, for a plow's bow wave (Exhaust); 0 where it has none.
        public float HalfWidth, Top;
        /// Where its own air hoses were fixed at each end (about its body's origin: OwnHoses).
        public (float3? Front, float3? Rear) HoseEnds;
        /// The way each end's own hose ran out of its fitting (OwnHoses), where it had one.
        public (float3? Front, float3? Rear) HoseWays;
    }

    /// A material's maps read: its colour (its alpha its holes, or a glass's opacity), its normal map, and its occlusion, roughness and
    /// metalness; whether it's glass, and whether it's a lamp's lens (a material named for its light).
    private sealed record Maps(ModelTextures.Map Albedo, ModelTextures.Map Normal, ModelTextures.Map AoRoughMetal, bool Glass, bool Lens, bool Number, bool Screen,
        string? Live = null);

    /// The most bytes of meshes and maps a frame uploads of the models being made (at least a piece a frame).
    private const int UploadBudget = 96 << 20;

    /// A loco's lamps (Lamps; their light as Settings.LocoLamps has its kind's): how much of a lamp's light Dim leaves, how far a ditch
    /// light's beam is turned out to its side, and how far ahead of its node a lamp's light starts; and Medium, halfway from Dim to bright.
    public const float Dim = 0.22f, Medium = (Dim + 1f) * 0.5f;
    private const float DitchOut = 0.12f, LampAhead = 0.15f;

    /// A model's files read and its maps decoded, as they come back from the background.
    private sealed record Read(Dictionary<string, List<(ModelFile.Shape Shape, Maps Maps, Detail Detail)>> Parts, Dictionary<string, float3> Origins, Gauges? Gauges, Controls? Controls,
        (float3? Front, float3? Rear) HoseEnds = default, Opens? Opens = null, (float3[], uint[]) Walls = default, (float3? Front, float3? Rear) HoseWays = default);

    private readonly Dictionary<string, Kit?> _kits = [];
    private readonly Dictionary<string, Task<Read?>> _reading = [];

    /// The model being made (its key, its kit so far, and its pieces left to make), and those made last frame: drawn from this frame on,
    /// as what they upload goes up at the top of the frame after they're made (none where a model wouldn't read).
    private (string Key, Kit Kit, IEnumerator<int> Pieces)? _making;
    private readonly Dictionary<string, Kit?> _made = [];

    /// The trains (VehiclePose.Key over TrainPoses.KeysPerTrain) with a model not made yet: none of their vehicles is drawn.
    private readonly HashSet<long> _waiting = [];

    /// Whether there's a train there whose models are still being read in: it isn't drawn yet.
    public bool Waiting => _waiting.Count > 0;

    private readonly List<Texture2D> _images = [];
    private readonly List<TextureBinding> _bindings = [];
    private List<VehiclePose> _poses = [];

    /// Where each vehicle's parts were drawn last frame and this (the world's metres, as the camera's; their turns), by the vehicle's key
    /// and the part's place among its parts.
    private Dictionary<(long Vehicle, int Part), ((double X, double Y, double Z) At, Quaternion Turn)> _before = [], _now = [];

    /// The size the maps are read at (the Vehicle textures setting's, when they were).
    private int _size = RailWerkz.Core.Settings.Settings.Current.VehicleTextures;

    private static readonly string[] BodyParts = ["Body", "Truck_Front", "Truck_Rear"], TruckParts = ["Frame", "Bolster", "Springs", "Axle_0", "Axle_1"],
        Axles = ["Axle_0", "Axle_1"];

    /// What of a vehicle's model is read: its body and trucks, its lamps' nodes (any whose name says Headlight or DitchLight), its
    /// exhaust stacks' (Exhaust), and its own trucks' wheelsets (a node whose name starts Wheelset: drawn apart from its truck, turning).
    private static bool BodyOrLamp(string name) => BodyParts.Contains(name) || LampOf(name) is not null || IsStack(name) || IsWheelset(name) || Gauges.IsGauge(name)
        || name is HoseFront or HoseRear || Opens.IsOpen(name);

    private static bool IsWheelset(string node) => node.StartsWith("Wheelset", StringComparison.OrdinalIgnoreCase);

    private static bool IsStack(string node) => node.Contains("Exhaust", StringComparison.OrdinalIgnoreCase);

    private static LampKind? LampOf(string node) =>
        node.Contains("DitchLight", StringComparison.OrdinalIgnoreCase) ? LampKind.Ditch
        : node.Contains("Headlight", StringComparison.OrdinalIgnoreCase) ? LampKind.Headlight : null;

    /// The vehicles to draw this frame.
    public void Set(List<VehiclePose> poses) => _poses = poses;

    /// The snow on a vehicle: how packed with snow its front is from plowing (0 to 1), the way it was going when it was (world, a unit
    /// vector), how deep the snow lying on its roof is (metres), and where its body was last frame (for how fast it's going).
    private sealed class VehicleSnow
    {
        public float Packed, Roof;
        public float3 Ahead;
        /// How fast it went last frame (metres a second) and which way (world, a unit vector; none standing).
        public float Speed;
        public float3 Going;
        public (double X, double Y, double Z) Was;
        /// The last Snowfall it was among the vehicles drawn in (_snowFrame).
        public long Seen;
    }

    private readonly Dictionary<long, VehicleSnow> _snowOn = [];
    private long _snowFrame;

    /// How deep snow can lie on a roof before it slides off (metres), how fast it's blown off one going faster than BlowsOffFrom (metres
    /// a second), and how fast plowing packs a front (a share for each metre plowed through a metre of snow: fully packed after about
    /// 400 m through 0.5 m of it), more for wet snow, which sticks.
    private const float RoofMost = 0.3f, BlowsOffFrom = 10f, BlowsOff = 0.002f, Packing = 0.005f;

    /// Once a frame (dt seconds on): the snow on every vehicle drawn. A plow's front packs with snow as it cuts through it, the further
    /// and deeper the more, wet snow sticking better than powder, and drops off slowly after, faster as it thaws. Snow settles on roofs as it falls on the ground (a vehicle first
    /// seen has what's lying, as far as a roof holds), is blown off at speed and thaws as the ground's does. Vehicles gone are let go.
    public void Snowfall(float dt)
    {
        Spin(dt);
        if (dt <= 0f)
            return;
        var weather = Weather.Now;
        var thaw = Math.Max(weather.Temperature, 0f);
        var falling = weather.Falling == Precipitation.Snow ? 0.05f * weather.Rate : weather.Falling == Precipitation.Sleet ? 0.015f * weather.Rate : 0f;
        _snowFrame++;
        foreach (var pose in _poses)
        {
            var at = pose.Body.At;
            if (!_snowOn.TryGetValue(pose.Key, out var snow))
                _snowOn[pose.Key] = snow = new VehicleSnow { Roof = Math.Min(weather.SnowDepth, RoofMost), Was = at };
            snow.Seen = _snowFrame;
            var speed = (float)Math.Sqrt((at.X - snow.Was.X) * (at.X - snow.Was.X) + (at.Y - snow.Was.Y) * (at.Y - snow.Was.Y) + (at.Z - snow.Was.Z) * (at.Z - snow.Was.Z)) / dt;
            var step = new float3((float)(at.X - snow.Was.X), (float)(at.Y - snow.Was.Y), (float)(at.Z - snow.Was.Z));
            snow.Was = at;
            // (A jump, the train put somewhere new, isn't speed.)
            if (speed > 80f)
                speed = 0f;
            snow.Speed = speed;
            snow.Going = speed > 0.1f ? step * (1f / (speed * dt)) : default;

            var (depth, plowing) = (pose.Snow.X, pose.Snow.Y);
            if (depth >= 0.03f && MathF.Abs(plowing) >= 0.5f)
            {
                var sticks = 0.6f + 0.8f * Math.Clamp((weather.Temperature + 8f) / 8f, 0f, 1f);
                snow.Packed = Math.Min(snow.Packed + MathF.Abs(plowing) * dt * depth * Packing * sticks, 1f);
                var ahead = Vector3.Transform(Vector3.UnitZ, pose.Body.Turn) * MathF.Sign(plowing);
                snow.Ahead = new float3(ahead.X, ahead.Y, ahead.Z);
            }
            else
                snow.Packed = Math.Max(snow.Packed - (0.001f + thaw * 0.0005f) * dt, 0f);

            snow.Roof += falling * dt / 3600f;
            snow.Roof -= (Math.Max(speed - BlowsOffFrom, 0f) * BlowsOff + thaw * 0.004f / 3600f) * dt;
            snow.Roof = Math.Clamp(snow.Roof, 0f, RoofMost);
        }

        // (Removing while going through is allowed: it doesn't disturb the walk.)
        foreach (var (key, snow) in _snowOn)
            if (snow.Seen != _snowFrame)
                _snowOn.Remove(key);
    }

    /// The snow on a vehicle as its parts are pushed (PartPush.Snow): the way it was plowing, as long as how packed its front is, and how
    /// deep the snow on its roof is.
    private float4 SnowOf(long vehicle) =>
        _snowOn.TryGetValue(vehicle, out var snow) ? new float4(snow.Ahead * snow.Packed, snow.Roof) : default;

    /// The PTC's screen drawn live (made the first time it's wanted), shown on the cab ridden in's PTC screens (their material
    /// ..._ptc_Live_Screen).
    public LiveScreen Ptc => _ptc ??= new LiveScreen(Highball.Screens.PtcScreen.Pixels, "ptc.screen");
    private LiveScreen? _ptc;

    /// The stock desk screens' and LED speedometers' (Screens.CabScreens: ..._ifd1_Live_Screen, ..._ifd2_Live_Screen,
    /// ..._speedo_Live_Screen).
    public LiveScreen Ifd1 => _ifd1 ??= new LiveScreen(Highball.Screens.CabScreens.IfdPixels, "ifd1.screen");
    public LiveScreen Ifd2 => _ifd2 ??= new LiveScreen(Highball.Screens.CabScreens.IfdPixels, "ifd2.screen");
    public LiveScreen Speedo => _speedo ??= new LiveScreen(Highball.Screens.CabScreens.SpeedoPixels, "speedo.screen");
    private LiveScreen? _ifd1, _ifd2, _speedo;

    /// What's been drawn on the live screens this frame put in their images (LiveScreen.Record).
    public void RecordLive(CommandBuffer cmd)
    {
        _ptc?.Record(cmd);
        _ifd1?.Record(cmd);
        _ifd2?.Record(cmd);
        _speedo?.Record(cmd);
    }

    /// A live screen by its name (a material's ..._<name>_Live_Screen); none for one the game doesn't draw.
    private LiveScreen? LiveNamed(string name) => name switch
    {
        "ptc" => Ptc,
        "ifd1" => Ifd1,
        "ifd2" => Ifd2,
        "speedo" => Speedo,
        _ => null,
    };

    /// The engine ridden in, in the cab view, and its cab's model (Livery.Cab), if it has one: its Body drawn in place of its model's
    /// (from the cab, the interior, its shell and the shell's copy of the body; never the body, whose own plain cab lies where the
    /// shell's is), once it's made (read the first time it's wanted; its model's Body till then). None, every engine as it is.
    public (long Key, string Model)? Cab { get; set; }

    /// A cab model read ahead of its being ridden in (the engine the player drives: Livery.Cab), kept once it's made: none, none.
    public string? CabAhead { get; set; }

    /// How far below a cab's lowest window its floor may lie (metres): its box inside (CabInside) is taken down this far.
    private const float BelowWindows = 1.6f;

    /// Inside the cab ridden in, in the cab view (its cab model's Body's windows, taken down to its floor and up to its ceiling, so
    /// nothing outside is drawn in the cab above the windows either), relative to the camera (the route's origin tile given): the box's
    /// middle, its turn and half its size. None outside the cab view, or till its cab's made.
    public CabInside? Inside(Tile origin, double cx, double cy, double cz)
    {
        if (Cab is not var (cabKey, cabModel) || KitOf(cabModel, CabBody, []) is not { Inside: var (low, high) } kit)
            return null;
        high = new float3(high.X, Math.Max(high.Y, kit.BodyTop ?? high.Y), high.Z);
        foreach (var pose in _poses)
        {
            if (pose.Key != cabKey)
                continue;
            low = new float3(low.X, low.Y - BelowWindows, low.Z);
            var middle = Vector3.Transform(new Vector3((low.X + high.X) * 0.5f, (low.Y + high.Y) * 0.5f, (low.Z + high.Z) * 0.5f), pose.Body.Turn);
            var at = pose.Body.At;
            var centre = new float3((float)(at.X - origin.I * Tiles.Size - cx) + middle.X, (float)(at.Y - cy) + middle.Y,
                (float)(at.Z + origin.J * Tiles.Size - cz) + middle.Z);
            return new CabInside(centre, pose.Body.Turn, (high - low) * 0.5f);
        }

        return null;
    }

    /// What of a cab's model is read: its Body, its gauges' pieces and its controls.
    private static bool CabBody(string name) => name == "Body" || Gauges.IsGauge(name) || Controls.IsControl(name) || Opens.IsOpen(name);

    /// Where a train being placed would go, its first vehicle (its key GhostKey): drawn only as its silhouette (DrawSilhouette, for
    /// VehicleOutline), none of it lit, shaded or casting a shadow; none while nothing's being placed.
    public VehiclePose? Ghost { get; set; }

    /// The ghost's key (no vehicle on the track has it).
    public const long GhostKey = long.MinValue;

    /// The models read in the background made ready to draw (once a frame, before they're drawn, the vehicles to draw set): those read
    /// at another size than the setting's now let go, and all read again at it; those made last frame put in; then pieces of those read
    /// made, up to UploadBudget; then which trains wait for a model.
    public void Update()
    {
        (_before, _now) = (_now, _before);
        _now.Clear();
        if (RailWerkz.Core.Settings.Settings.Current.VehicleTextures is var size && size != _size)
        {
            Unload();
            _size = size;
        }

        foreach (var (key, kit) in _made)
            _kits[key] = kit;
        _made.Clear();

        for (var budget = UploadBudget; budget > 0;)
        {
            if (_making is not { } making)
            {
                if (NextRead() is not var (key, read))
                    break;
                if (read is null)
                {
                    _made[key] = null;
                    continue;
                }

                var kit = Begin(read);
                _making = making = (key, kit, Build(read, key, kit).GetEnumerator());
            }

            if (making.Pieces.MoveNext())
                budget -= making.Pieces.Current;
            else
            {
                _made[making.Key] = making.Kit;
                _making = null;
            }
        }

        if (CabAhead is { } ahead)
            KitOf(ahead, CabBody, []);

        // (Every model of a train asked for at once, so it comes in whole.)
        _waiting.Clear();
        foreach (var pose in _poses)
            if (!(pose.Parts is { } made ? made.All(p => parts.Of(p).Ready) : Done(pose.Model, BodyOrLamp, pose.Hide)) | (pose.Trucks is { } trucks && !Done(trucks, TruckParts.Contains, [])) | !Done(pose.Coupler, _ => false, [], whole: true)
                | (pose.OpenCoupler is { } open && !Done(open, _ => false, [], whole: true))
                | Devices(pose).Any(d => !Done(d.Model, _ => false, [], whole: true)))
                _waiting.Add(pose.Key / TrainPoses.KeysPerTrain);
    }

    /// A model read in the background that's come back (and its key; none where it wouldn't read), those read at another size let go.
    private (string Key, Read? Read)? NextRead()
    {
        foreach (var (key, task) in _reading)
        {
            if (!task.IsCompleted)
                continue;
            _reading.Remove(key);
            if (key.EndsWith(SizeKey, StringComparison.Ordinal))
                return (key, task.IsCompletedSuccessfully ? task.Result : null);
        }

        return null;
    }

    private string SizeKey => "|" + _size.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// A model's key: its file, the materials left out, and the size its maps are read at.
    private string KeyOf(string path, string[] hide) => path + "|" + string.Join(',', hide) + SizeKey;

    /// A model's kit, asked for the first time it's wanted (none till it's made, or if it wouldn't read).
    private Kit? KitOf(string path, Func<string, bool> names, string[] hide, bool whole = false)
    {
        var key = KeyOf(path, hide);
        if (_kits.TryGetValue(key, out var kit))
            return kit;
        var size = _size;
        if (!_reading.ContainsKey(key) && !_made.ContainsKey(key) && _making?.Key != key)
            _reading[key] = Task.Run(() => ReadModel(path, names, hide, whole, size));
        return null;
    }

    /// Whether a model's done with: made, or found not to read (asked for, if it hasn't been).
    private bool Done(string path, Func<string, bool> names, string[] hide, bool whole = false) =>
        KitOf(path, names, hide, whole) is not null || _kits.ContainsKey(KeyOf(path, hide));

    private static Read? ReadModel(string path, Func<string, bool> names, string[] hide, bool whole, int size)
    {
        try
        {
            var origins = new Dictionary<string, float3>();
            var groups = whole ? new Dictionary<string, List<(ModelFile.Shape Shape, ModelFile.Look Look)>> { ["Whole"] = ModelFile.ReadLooks(path) } : ModelFile.ReadNodes(path, names, origins, n => IsWheelset(n) || Opens.IsOpen(n));
            // (A model with no nodes of its own named, a road vehicle's that's placed too: all of it its body.)
            if (groups.Count == 0 && names("Body"))
                groups["Body"] = ModelFile.ReadLooks(path);
            // (Its own air hoses left out: they're hung apart, moving.)
            (float3?, float3?) hoses = default, hoseWays = default;
            if (!whole && groups.TryGetValue("Body", out var body))
            {
                var shapes = body.Select(l => l.Shape).ToArray();
                var own = OwnHoses(shapes, [.. body.Select(l => l.Look.Name)], origins.GetValueOrDefault("Body"));
                (hoses, hoseWays) = ((own.Front, own.Rear), (own.FrontWay, own.RearWay));
                if (origins.TryGetValue(HoseFront, out var front) && origins.TryGetValue(HoseRear, out var rear))
                    (hoses, hoseWays) = ((front - origins.GetValueOrDefault("Body"), rear - origins.GetValueOrDefault("Body")), default);
                groups["Body"] = [.. body.Select((l, k) => (shapes[k], l.Look))];
            }

            // (A material's maps read once however many parts it's in: a display's many pieces share theirs.)
            var maps = new Dictionary<string, Maps>();
            var looks = groups.ToDictionary(g => g.Key, g => g.Value.Where(l => !hide.Contains(l.Look.Name) && l.Shape.Indices.Length > 0)
                .Select(l => (l.Shape, Maps: maps.TryGetValue(l.Look.Name, out var m) ? m : maps[l.Look.Name] = MapsOf(path, l.Look, size))).ToList());
            // (Its pieces made cheaper to draw, a dense model's given lower levels of detail: its glass, lenses, number faces, screens and
            // parts that open always whole.)
            var optimized = MeshOptimize.Process(path, $"{whole}|{string.Join(',', hide)}|{string.Join(',', looks.Keys)}",
                [.. looks.SelectMany(p => p.Value.Select(l => (l.Shape, !(Opens.IsOpen(p.Key) || l.Maps.Glass || l.Maps.Lens || l.Maps.Number || l.Maps.Screen))))]);
            var next = 0;
            var parts = looks.ToDictionary(p => p.Key, p => p.Value.Select(l => (optimized[next].Shape, l.Maps, optimized[next++].Detail)).ToList());
            var opens = whole ? null : Opens.Of(path);
            return new Read(parts, origins, whole ? null : Gauges.Of(path), whole ? null : Controls.Of(path), hoses, opens,
                opens is null ? ([], []) : WallsOf(parts, origins, opens), hoseWays);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException
            or IndexOutOfRangeException or UnauthorizedAccessException)
        {
            Log.Warn($"Vehicles: {path}: {e.Message}");
            return null;
        }
    }

    /// A material's maps: its texture set's (Textures/<its colour image's name, less _Colour>/<size>/, beside the model's folder, or
    /// Textures/<size>/ for a model with just the one), at the size given or the biggest it has under it (else its smallest),
    /// compressed, but a colour with an Opacity map (its alpha) or a glass's (its alpha its material's), kept whole so its alpha's kept;
    /// a map the set hasn't, flat; with no set, its model's own colour, a flat normal map, and its roughness and metalness as its
    /// material says.
    private static Maps MapsOf(string model, ModelFile.Look look, int size)
    {
        var name = look.ImageName is { } image && image.EndsWith("_Colour", StringComparison.Ordinal) ? image[..^"_Colour".Length] : look.ImageName;
        // (Its set's own folder under Textures; or, a model with one set (the coupler's), Textures itself.)
        var textures = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(model)!, "..", "Textures"));
        List<int> SizesIn(string folder) => GroundTextures.Sizes.Where(s => File.Exists(Path.Combine(folder, GroundTextures.SizeName(s), $"{name}_Albedo.png"))).ToList();
        string? set = null;
        List<int> sizes = [];
        foreach (var folder in name is null ? [] : new[] { Path.Combine(textures, name), textures })
            if (Directory.Exists(folder) && SizesIn(folder) is { Count: > 0 } found)
            {
                (set, sizes) = (folder, found);
                break;
            }

        Maps maps;
        // (A road vehicle's painted as the models placed are: Body|<x>.png, in the textures they share, its maps beside it.)
        if (look.Name.IndexOf('|') is > 0 and var bar && Path.Combine(PlacedFiles.Textures, look.Name[(bar + 1)..]) is var painted && File.Exists(painted))
        {
            var stem = Path.Combine(Path.GetDirectoryName(painted)!, Path.GetFileNameWithoutExtension(painted));
            maps = new Maps(ModelTextures.Compressed(painted, BlockCompress.Kind.Color),
                File.Exists(stem + "_Normal.png") ? ModelTextures.Compressed(stem + "_Normal.png", BlockCompress.Kind.Normal) : ModelTextures.Solid(0.5f, 0.5f, 1f),
                File.Exists(stem + "_AoRoughMetal.png") ? ModelTextures.Compressed(stem + "_AoRoughMetal.png", BlockCompress.Kind.Data) : ModelTextures.Solid(1f, look.Roughness, look.Metallic),
                false, false, false, false, null);
        }
        else if (sizes.Count > 0)
        {
            var folder = Path.Combine(set!, GroundTextures.SizeName(sizes.Where(s => s <= size).DefaultIfEmpty(sizes.Min()).Max()));
            var (colour, opacity) = (Path.Combine(folder, $"{name}_Albedo.png"), Path.Combine(folder, $"{name}_Opacity.png"));
            ModelTextures.Map albedo;
            // (Kept whole where it has holes or it's glass, and on a display's screen: block compression blots the flat dark round its
            // coloured words.)
            if (File.Exists(opacity) || look.Blend || IsScreen(look))
            {
                var whole = ModelTextures.Decode(colour);
                if (File.Exists(opacity) && ModelTextures.Decode(opacity) is { } holes && holes.Width == whole.Width && holes.Height == whole.Height)
                    for (var k = 0; k < whole.Rgba.Length; k += 4)
                        whole.Rgba[k + 3] = holes.Rgba[k];
                albedo = Faded(whole, look);
            }
            else
                albedo = ModelTextures.Compressed(colour, BlockCompress.Kind.Color);

            var (normal, arm) = (Path.Combine(folder, $"{name}_Normal.png"), Path.Combine(folder, $"{name}_AoRoughMetal.png"));
            maps = new Maps(albedo, File.Exists(normal) ? ModelTextures.Compressed(normal, BlockCompress.Kind.Normal) : ModelTextures.Solid(0.5f, 0.5f, 1f),
                File.Exists(arm) ? ModelTextures.Compressed(arm, BlockCompress.Kind.Data) : ModelTextures.Solid(1f, look.Roughness, look.Metallic), look.Blend, IsLens(look), IsNumber(look), IsScreen(look),
                LiveOf(look));
        }
        else
            maps = new Maps(Faded(ModelTextures.Decode(look, Path.GetFileNameWithoutExtension(model)), look), ModelTextures.Solid(0.5f, 0.5f, 1f),
                ModelTextures.Solid(1f, look.Roughness, look.Metallic), look.Blend, IsLens(look), IsNumber(look), IsScreen(look), LiveOf(look));

        return maps;
    }

    /// A colour's pixels, a glass's alpha taken down by its material's.
    private static ModelTextures.Pixels Faded(ModelTextures.Pixels albedo, ModelFile.Look look)
    {
        if (look.Blend)
            for (var k = 3; k < albedo.Rgba.Length; k += 4)
                albedo.Rgba[k] = (byte)Math.Clamp((int)MathF.Round(albedo.Rgba[k] * look.Colour.W), 0, 255);
        return albedo;
    }

    /// Whether a material's a lamp's lens: its name ends with _Light (the AC4400CW's AC44_Light; not its AC44_M-Light, the black housing
    /// round it), its glass apart.
    private static bool IsLens(ModelFile.Look look) => !look.Blend && look.Name.EndsWith("_Light", StringComparison.OrdinalIgnoreCase);

    /// Whether a material's a number face (vehicle_number.glsl): its name starts with Number.
    private static bool IsNumber(ModelFile.Look look) => look.Name.StartsWith("Number", StringComparison.OrdinalIgnoreCase);

    /// Whether a material's a cab display's screen (lit from within: vehicle.frag): its name ends with _Screen, its glass apart.
    private static bool IsScreen(ModelFile.Look look) => !look.Blend && look.Name.EndsWith("_Screen", StringComparison.OrdinalIgnoreCase);

    /// A live screen's name, where a material's one (named ..._<name>_Live_Screen: ES44AH_ptc_Live_Screen, ptc).
    private static string? LiveOf(ModelFile.Look look)
    {
        const string live = "_Live_Screen";
        if (!IsScreen(look) || !look.Name.EndsWith(live, StringComparison.OrdinalIgnoreCase))
            return null;
        var stem = look.Name[..^live.Length];
        return stem[(stem.LastIndexOf('_') + 1)..].ToLowerInvariant();
    }

    /// A model read's kit, its parts still to make (Build): where its parts' origins are, how tall its springs stand, and its lamps.
    private static Kit Begin(Read read) => new()
    {
        Origins = read.Origins,
        HoseEnds = read.HoseEnds,
        HoseWays = read.HoseWays,
        Gauges = read.Gauges,
        Controls = read.Controls,
        Opens = read.Opens,
        Hits = read.Parts.Where(p => Controls.IsControl(p.Key) || Opens.IsOpen(p.Key)).ToDictionary(p => p.Key, p => HitsOf(p.Value)),
        Walls = read.Walls.Item1 is null ? ([], []) : read.Walls,
        SpringHeight = read.Parts.TryGetValue("Springs", out var springs) ? springs.SelectMany(l => l.Shape.Positions).Select(p => p.Y).DefaultIfEmpty().Max() : 0f,
        HalfWidth = read.Parts.TryGetValue("Body", out var body) ? body.SelectMany(l => l.Shape.Positions).Select(p => MathF.Abs(p.X)).DefaultIfEmpty().Max() : 0f,
        Top = body is not null ? body.SelectMany(l => l.Shape.Positions).Select(p => p.Y).DefaultIfEmpty().Max() : 0f,
        // (Its lamps' and stacks' places from its body's origin, as its body's drawn about it.)
        Lamps = [.. read.Origins.Where(o => LampOf(o.Key) is not null).Select(o => (LampOf(o.Key)!.Value, o.Value - read.Origins.GetValueOrDefault("Body")))],
        Stacks = [.. read.Origins.Where(o => IsStack(o.Key)).Select(o => o.Value - read.Origins.GetValueOrDefault("Body"))],
        Wheelsets = [.. read.Origins.Where(o => IsWheelset(o.Key)).Select(o => WheelsetOf(o.Key, o.Value, read.Origins))],
    };

    /// How near a part that opens a Body triangle is taken as what may hide it, and how far in front of it one must be to (metres).
    private const float WallReach = 0.3f, WallSlack = 0.01f;

    /// A model's Body triangles (not its glass) within WallReach of the box round any of its parts that open (each about the body's
    /// origin), each piece's whole level.
    private static (float3[], uint[]) WallsOf(Dictionary<string, List<(ModelFile.Shape Shape, Maps Maps, Detail Detail)>> parts, Dictionary<string, float3> origins,
        Opens opens)
    {
        var body = origins.GetValueOrDefault("Body");
        var boxes = new List<(Vector3 Min, Vector3 Max)>();
        foreach (var part in opens.Parts)
            if (parts.TryGetValue(part.Node, out var looks))
            {
                var o = Of(origins.GetValueOrDefault(part.Node) - body);
                var points = looks.SelectMany(l => l.Shape.Positions).Select(p => Of(p) + o).ToArray();
                if (points.Length > 0)
                    boxes.Add((points.Aggregate(Vector3.Min) - new Vector3(WallReach), points.Aggregate(Vector3.Max) + new Vector3(WallReach)));
            }

        var (positions, indices) = (new List<float3>(), new List<uint>());
        if (!parts.TryGetValue("Body", out var walls))
            return ([], []);
        bool Near(float3 p) => boxes.Any(b => p.X >= b.Min.X && p.Y >= b.Min.Y && p.Z >= b.Min.Z && p.X <= b.Max.X && p.Y <= b.Max.Y && p.Z <= b.Max.Z);
        foreach (var (shape, maps, detail) in walls)
        {
            if (maps.Glass)
                continue;
            var (from, count) = (detail.Levels[0].First, detail.Levels[0].Count);
            for (var k = from; k + 2 < from + count; k += 3)
            {
                var (a, b, c) = (shape.Positions[shape.Indices[k]], shape.Positions[shape.Indices[k + 1]], shape.Positions[shape.Indices[k + 2]]);
                if (!Near(a) && !Near(b) && !Near(c))
                    continue;
                indices.AddRange([(uint)positions.Count, (uint)positions.Count + 1, (uint)positions.Count + 2]);
                positions.AddRange([a, b, c]);
            }
        }

        return ([.. positions], [.. indices]);
    }

    /// A part's triangles, its pieces' together (each piece's whole level).
    private static (float3[], uint[]) HitsOf(List<(ModelFile.Shape Shape, Maps Maps, Detail Detail)> looks)
    {
        var (positions, indices) = (new List<float3>(), new List<uint>());
        foreach (var (shape, _, detail) in looks)
        {
            var first = (uint)positions.Count;
            positions.AddRange(shape.Positions);
            var (from, count) = (detail.Levels[0].First, detail.Levels[0].Count);
            for (var k = from; k < from + count; k++)
                indices.Add(first + shape.Indices[k]);
        }

        return ([.. positions], [.. indices]);
    }

    /// A wheelset's part, whether it's under the front truck (whichever of the two trucks' origins is nearer it), and where its axle is
    /// from that truck's.
    private static (string, bool, float3) WheelsetOf(string part, float3 at, Dictionary<string, float3> origins)
    {
        var (front, rear) = (origins.GetValueOrDefault("Truck_Front"), origins.GetValueOrDefault("Truck_Rear"));
        var nearFront = Vector3.DistanceSquared(Of(at), Of(front)) <= Vector3.DistanceSquared(Of(at), Of(rear));
        return (part, nearFront, at - (nearFront ? front : rear));
    }

    private static Vector3 Of(float3 v) => new(v.X, v.Y, v.Z);

    /// A model read's pieces made into its kit one at a time (each its mesh and its maps, uploaded at the top of the next frame), giving
    /// how many bytes each uploads.
    private IEnumerable<int> Build(Read read, string key, Kit kit)
    {
        var name = Path.GetFileNameWithoutExtension(key.Split('|')[0]);
        var bound = new Dictionary<Maps, (TextureBinding Maps, TextureBinding? Live, LiveScreen? Screen)>(ReferenceEqualityComparer.Instance);
        foreach (var (part, looks) in read.Parts)
        {
            var pieces = kit.Parts[part] = [];
            foreach (var (shape, maps, detail) in looks)
            {
                var vertices = new TrackVertex[shape.Positions.Length];
                for (var k = 0; k < vertices.Length; k++)
                    vertices[k] = new TrackVertex(shape.Positions[k], shape.Normals[k], shape.Uvs[k],
                        shape.Open is { } open ? new float2(1f - Math.Clamp(open[k], 0f, 1f), 0f) : default);
                // (A material's maps made once, every piece of it bound to them.)
                var bytes = 0;
                if (!bound.TryGetValue(maps, out var binding))
                {
                    Texture2D[] images = [ModelTextures.Make(maps.Albedo, "vehicles." + name, later: true), ModelTextures.Make(maps.Normal, "vehicles." + name, colour: false, later: true),
                        ModelTextures.Make(maps.AoRoughMetal, "vehicles." + name, colour: false, later: true)];
                    binding = (new TextureBinding(images), null, null);
                    // (A live screen's: its live image for its colour, its own normal and occlusion maps.)
                    if (maps.Live is { } live && LiveNamed(live) is { } screen)
                    {
                        const VkImageLayout sampled = VkImageLayout.ShaderReadOnlyOptimal;
                        binding = (binding.Maps, new TextureBinding((screen.Sampler, screen.View, LiveScreen.Layout), (images[1].Sampler, images[1].View, sampled),
                            (images[2].Sampler, images[2].View, sampled)), screen);
                        _bindings.Add(binding.Live!);
                    }

                    bound[maps] = binding;
                    _images.AddRange(images);
                    _bindings.Add(binding.Maps);
                    bytes = maps.Albedo.Bytes + maps.Normal.Bytes + maps.AoRoughMetal.Bytes;
                }

                var reach = 0f;
                foreach (var p in shape.Positions)
                    reach = MathF.Max(reach, MathF.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z));
                pieces.Add(new Piece(binding.Maps, Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, shape.Indices, later: true, name: "vehicles.mesh"), maps.Glass, maps.Lens, maps.Number,
                    maps.Screen, detail, binding.Live, binding.Screen, reach));
                if (part == "Body")
                    foreach (var p in shape.Positions)
                        kit.BodyTop = Math.Max(kit.BodyTop ?? p.Y, p.Y);
                if (part == "Body" && maps.Glass)
                    kit.Glass.AddRange(shape.Positions);
                yield return bytes + vertices.Length * Marshal.SizeOf<TrackVertex>() + shape.Indices.Length * sizeof(uint);
            }
        }
    }

    /// Each part of each vehicle that's drawn (near enough, and as sees says), with where its origin is from the camera (and, its w,
    /// how much of its height it keeps) and its turn.
    private IEnumerable<(List<Piece> Pieces, float4 Offset, Quaternion Turn, VehicleLights Lights, float2 Number, (long, int) Key, float Glyph)> Placed(Tile origin, double cx, double cy, double cz,
        Func<float3, float, bool> sees) => Placed(_poses, origin, cx, cy, cz, sees);

    /// The same of some poses (the ghost's, its models asked for as it's drawn).
    private IEnumerable<(List<Piece> Pieces, float4 Offset, Quaternion Turn, VehicleLights Lights, float2 Number, (long, int) Key, float Glyph)> Placed(IReadOnlyList<VehiclePose> poses,
        Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        float3 Offset((double X, double Y, double Z) at) =>
            new((float)(at.X - origin.I * Tiles.Size - cx), (float)(at.Y - cy), (float)(at.Z + origin.J * Tiles.Size - cz));
        static float4 Whole(float3 at) => new(at, 1f);

        foreach (var pose in poses)
        {
            if (pose.Key != GhostKey && _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain))
                continue;
            var part = 0;
            var centre = Offset(pose.Body.At);
            if (MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) > DrawReach || !sees(centre + new float3(0f, 2f, 0f), 18f))
                continue;
            // (Its parts, those the vehicles placed are drawn from.)
            foreach (var its in pose.Parts ?? [])
                if (parts.Of(its) is { Ready: true } dressed)
                {
                    var p = Vector3.Transform(Of(its.At), pose.Body.Turn);
                    yield return (PiecesOf(dressed), Whole(centre + new float3(p.X, p.Y, p.Z)), pose.Body.Turn, default, default, (pose.Key, part++), 0f);
                }

            if (pose.Parts is null && KitOf(pose.Model, BodyOrLamp, pose.Hide) is { } body)
            {
                // (The engine ridden in, from its cab: its cab's Body, once that's made.)
                var shown = Cab is var (cabKey, cabModel) && cabKey == pose.Key && pose.Key != GhostKey && KitOf(cabModel, CabBody, []) is { } cab
                    && cab.Parts.ContainsKey("Body") ? cab : body;
                if (shown.Parts.GetValueOrDefault("Body") is { } meshes)
                    yield return (meshes, Whole(centre), pose.Body.Turn, pose.Lights, pose.Number, (pose.Key, part++), 0f);
                // (Its live displays, as its readings have them: each piece about the body's origin.)
                if (shown.Gauges is { } gauges)
                    foreach (var piece in GaugeParts(shown, gauges, pose, centre))
                        yield return piece;
                // (Its controls, each turned about its pivot as far as it's set (a push button slid along its way).)
                if (shown.Controls is { } controls)
                    for (var k = 0; k < controls.Levers.Length; k++)
                    {
                        var lever = controls.Levers[k];
                        if (!shown.Parts.TryGetValue(lever.Node, out var handle))
                            continue;
                        var o = shown.Origins.GetValueOrDefault(lever.Node) - shown.Origins.GetValueOrDefault("Body");
                        var p = Vector3.Transform(new Vector3(o.X, o.Y, o.Z) + Controls.Slide(lever, LeverValue(lever)), pose.Body.Turn);
                        var turned = pose.Body.Turn * Controls.Turn(lever, LeverValue(lever));
                        yield return (handle, Whole(centre + new float3(p.X, p.Y, p.Z)), turned, default, default, (pose.Key, ControlKeys + k), 0f);
                        // (What slides round with it, turned with it about the same pivot.)
                        for (var j = 0; j < lever.Follows.Length; j++)
                            if (shown.Parts.TryGetValue(lever.Follows[j], out var follower))
                                yield return (follower, Whole(centre + new float3(p.X, p.Y, p.Z)), turned, default, default, (pose.Key, FollowerKeys + k * 8 + j), 0f);
                    }
                // (Its parts that open, each as far open as it is (its grab with it), about its hinge or along its slide.)
                if (shown.Opens is { } opens)
                    for (var k = 0; k < opens.Parts.Length; k++)
                    {
                        var open = opens.Parts[k];
                        var amount = OpenOf(pose.Key, open.Name);
                        var o = shown.Origins.GetValueOrDefault(open.Node) - shown.Origins.GetValueOrDefault("Body");
                        var p = Vector3.Transform(new Vector3(o.X, o.Y, o.Z) + Opens.Shift(open, amount), pose.Body.Turn);
                        var (at, turned) = (Whole(centre + new float3(p.X, p.Y, p.Z)), pose.Body.Turn * Opens.Turn(open, amount));
                        if (shown.Parts.TryGetValue(open.Node, out var moving))
                            yield return (moving, at, turned, default, default, (pose.Key, OpenKeys + k * 2), 0f);
                        if (open.Grab is { } grabbed && shown.Parts.TryGetValue(grabbed, out var grab))
                        {
                            // (Turned about its own spindle too, as far as the part's open: a door's handle.)
                            var (shift, spin) = Opens.GrabPose(open, amount);
                            var g = Vector3.Transform(shift, turned);
                            yield return (grab, Whole(new float3((float)at.X + g.X, (float)at.Y + g.Y, (float)at.Z + g.Z)), turned * spin, default, default,
                                (pose.Key, OpenKeys + k * 2 + 1), 0f);
                        }
                    }
                if (pose.Trucks is null)
                {
                    if (body.Parts.TryGetValue("Truck_Front", out var front))
                        yield return (front, Whole(Offset(pose.FrontTruck.At)), pose.FrontTruck.Turn, default, default, (pose.Key, part++), 0f);
                    if (body.Parts.TryGetValue("Truck_Rear", out var rear))
                        yield return (rear, Whole(Offset(pose.RearTruck.At)), pose.RearTruck.Turn, default, default, (pose.Key, part++), 0f);
                    // (Each wheelset where its axle is on its truck, turned with it, and about its axle as far as it's rolled.)
                    foreach (var (name, onFront, axle) in body.Wheelsets)
                    {
                        var (at, spin) = onFront ? (pose.FrontTruck, pose.FrontSpin) : (pose.RearTruck, pose.RearSpin);
                        spin += _spun.GetValueOrDefault(pose.Key);
                        if (!body.Parts.TryGetValue(name, out var wheels))
                            continue;
                        var p = Vector3.Transform(Of(axle), at.Turn);
                        yield return (wheels, Whole(Offset(at.At) + new float3(p.X, p.Y, p.Z)), at.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)spin),
                            default, default, (pose.Key, part++), 0f);
                    }
                }
            }

            if (pose.Trucks is { } trucks && KitOf(trucks, TruckParts.Contains, []) is { } truck)
                foreach (var (at, rolled) in new[] { (pose.FrontTruck, pose.FrontSpin), (pose.RearTruck, pose.RearSpin) })
                {
                    var spin = rolled + _spun.GetValueOrDefault(pose.Key);
                    // (Each part at its node's place on the truck (the truck's origin is on the railhead under its centre pin; its parts'
                    // are up at its axles' height), so far down in the truck's own up: its frame turned with it; its bolster pressed down
                    // by the car's weight and its springs squashed under it, from their feet; each axle turned as far as it's rolled.)
                    var place = Offset(at.At);
                    float3 On(string part, float down = 0f)
                    {
                        var o = truck.Origins.GetValueOrDefault(part);
                        var p = Vector3.Transform(new Vector3(o.X, o.Y - down, o.Z), at.Turn);
                        return place + new float3(p.X, p.Y, p.Z);
                    }

                    var sag = (float)pose.Sag;
                    if (truck.Parts.TryGetValue("Frame", out var frame))
                        yield return (frame, Whole(On("Frame")), at.Turn, default, default, (pose.Key, part++), 0f);
                    if (truck.Parts.TryGetValue("Bolster", out var bolster))
                        yield return (bolster, Whole(On("Bolster", sag)), at.Turn, default, default, (pose.Key, part++), 0f);
                    if (truck.Parts.TryGetValue("Springs", out var springs) && truck.SpringHeight > 0f)
                        yield return (springs, new float4(On("Springs"), Math.Max(1f - sag / truck.SpringHeight, 0.2f)), at.Turn, default, default, (pose.Key, part++), 0f);
                    var turning = at.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)spin);
                    foreach (var axle in Axles)
                        if (truck.Parts.TryGetValue(axle, out var wheels))
                            yield return (wheels, Whole(On(axle)), turning, default, default, (pose.Key, part++), 0f);
                }

            foreach (var (rear, at) in new[] { (false, pose.FrontCoupler), (true, pose.RearCoupler) })
                if (KitOf(pose.CouplerAt(rear), _ => false, [], whole: true) is { } coupler && coupler.Parts.TryGetValue("Whole", out var heads))
                    yield return (heads, Whole(Offset(at.At)), at.Turn, default, default, (pose.Key, part++), 0f);

            // (What it's carrying.)
            if (pose.Loads is { } loads)
                for (var k = 0; k < loads.Count; k++)
                    if (KitOf(loads[k].Model, _ => false, [], whole: true) is { } carried && carried.Parts.TryGetValue("Whole", out var load))
                    {
                        var up = Vector3.Transform(new Vector3(0f, loads[k].Up, 0f), pose.Body.Turn);
                        yield return (load, Whole(centre + new float3(up.X, up.Y, up.Z)), pose.Body.Turn, default, default, (pose.Key, LoadKeys + k), 0f);
                    }

            // (Its air hoses.)
            if (pose.Key != GhostKey && _hoses.TryGetValue(pose.Key, out var hoses))
                foreach (var bit in hoses)
                    yield return (bit.Pieces, new float4(Offset(bit.At), bit.Tall), bit.Turn, default, default, (pose.Key, bit.Key), 0f);

            // (What's hung on its couplers, its back to whatever's behind: an EOT's lens as its light flashes.)
            foreach (var (model, on, front) in Devices(pose))
                if (KitOf(model, _ => false, [], whole: true) is { } device && device.Parts.TryGetValue("Whole", out var hung))
                {
                    var (place, turn) = HungOn(on);
                    var lit = model == EotModel ? EotLit : 0f;
                    yield return (hung, Whole(Offset(place)), turn, new VehicleLights(lit, lit, lit, lit), default, (pose.Key, DeviceKeys + (front ? 0 : 1)), 0f);
                }
        }
    }

    /// A part's pieces (its mesh and maps PartModels', kept there).
    private List<Piece> PiecesOf(PartModels.Dressed part) => _partPieces.GetValue(part, static part =>
        [.. part.Model!.Pieces.Select((detail, k) => new Piece(part.Maps[k], part.Model.Mesh, false, false, false, false, detail, Reach: part.Model.Reach))]);

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModels.Dressed, List<Piece>> _partPieces = [];

    /// A kit's gauges' pieces as a vehicle's readings have them (each a part keyed apart from the vehicle's others, GaugeKeys on, so a
    /// lamp coming on or going off doesn't move the rest's keys): each readout's digits with their glyphs, each piece shown that's to be,
    /// each moving piece where its reading puts it; about the body's origin (centre: where it is from the camera), turned with it.
    private static IEnumerable<(List<Piece> Pieces, float4 Offset, Quaternion Turn, VehicleLights Lights, float2 Number, (long, int) Key, float Glyph)> GaugeParts(Kit kit,
        Gauges gauges, VehiclePose pose, float3 centre)
    {
        var body = kit.Origins.GetValueOrDefault("Body");
        var turn = pose.Body.Turn;
        var key = GaugeKeys;
        float4 At(string node, Vector3 moved)
        {
            var o = kit.Origins.GetValueOrDefault(node) - body;
            var p = Vector3.Transform(new Vector3(o.X, o.Y, o.Z) + moved, turn);
            return new float4(centre + new float3(p.X, p.Y, p.Z), 1f);
        }

        foreach (var readout in gauges.Readouts)
        {
            var value = Gauges.ValueOf(pose.Readings, readout.Reading);
            foreach (var (node, place) in readout.Slots.Append((readout.Dot ?? "", 0)))
            {
                key++;
                if (node.Length > 0 && kit.Parts.TryGetValue(node, out var digit))
                    yield return (digit, At(node, Gauges.Shift(readout, place, value)), turn, default, default, (pose.Key, key), Gauges.Glyph(readout, place, value) + 1f);
            }
        }

        foreach (var show in gauges.Shows)
        {
            key++;
            if (MathF.Round(Gauges.ValueOf(pose.Readings, show.Reading)) == show.Is && kit.Parts.TryGetValue(show.Node, out var shown))
                yield return (shown, At(show.Node, Vector3.Zero), turn, default, default, (pose.Key, key), 0f);
        }

        foreach (var move in gauges.Moves)
        {
            key++;
            var reading = Gauges.ValueOf(pose.Readings, move.Reading);
            if (!kit.Parts.TryGetValue(move.Node, out var moving) || !(reading >= move.HiddenBelow))
                continue;
            var (moved, turned) = Gauges.Pose(move, reading);
            yield return (moving, At(move.Node, moved), turn * turned, default, default, (pose.Key, key), 0f);
        }
    }

    /// Where a vehicle's gauges' parts' keys start (past any of its own parts'), its controls' (past its gauges') and what turns with them.
    private const int GaugeKeys = 1000, ControlKeys = 5000, FollowerKeys = 6000, OpenKeys = 8000;

    /// How far each vehicle's parts that open are open (by its key, then the part's name: Opens.Part.Name; 0 shut to 1 open; one not
    /// given, shut).
    public Dictionary<long, Dictionary<string, float>> Opened { get; } = [];

    private float OpenOf(long key, string name) => Opened.TryGetValue(key, out var parts) && parts.TryGetValue(name, out var open) ? open : 0f;

    /// The parts that open of the cab ridden in, once its model's made.
    public Opens? CabOpens => Cab is var (_, model) ? KitOf(model, CabBody, [])?.Opens : null;

    /// The part that opens of the cab ridden in that a ray meets first on what's clicked of it (its grab; none, all of it), as far open
    /// as it is (from and way in its body's own axes, from its body's origin), and how far along the ray; none if it meets none.
    public (Opens.Part Part, float Along)? OpenUnder(Vector3 from, Vector3 way)
    {
        if (Cab is not var (cabKey, model) || KitOf(model, CabBody, []) is not { Opens: { } opens } kit)
            return null;
        (Opens.Part, float)? best = null;
        foreach (var part in opens.Parts)
        {
            if (!kit.Hits.TryGetValue(part.Grab ?? part.Node, out var hits))
                continue;
            var amount = OpenOf(cabKey, part.Name);
            var o = kit.Origins.GetValueOrDefault(part.Node) - kit.Origins.GetValueOrDefault("Body");
            var back = Quaternion.Conjugate(Opens.Turn(part, amount));
            var (start, dir) = (Vector3.Transform(from - new Vector3(o.X, o.Y, o.Z) - Opens.Shift(part, amount), back), Vector3.Transform(way, back));
            var (positions, indices) = hits;
            for (var k = 0; k + 2 < indices.Length; k += 3)
                if (Meets(start, dir, Of(positions[indices[k]]), Of(positions[indices[k + 1]]), Of(positions[indices[k + 2]])) is { } along
                    && (best is null || along < best.Value.Item2))
                    best = (part, along);
        }

        // (None where the cab's own walls are in front of it: an outside part seen only through glass or what's open.)
        if (best is var (_, at))
        {
            var (walls, wallIndices) = kit.Walls;
            for (var k = 0; k + 2 < wallIndices.Length; k += 3)
                if (Meets(from, way, Of(walls[wallIndices[k]]), Of(walls[wallIndices[k + 1]]), Of(walls[wallIndices[k + 2]])) is { } along && along < at - WallSlack)
                    return null;
        }

        return best;
    }

    /// How far each of the cab ridden in's levers is set (by its name: Controls.Lever.Name; one not given, at its low end).
    public Dictionary<string, float> CabLevers { get; } = [];

    private float LeverValue(Controls.Lever lever) => CabLevers.TryGetValue(lever.Name, out var value) ? value : lever.Low;

    /// The control under the pointer in the cab ridden in (its lever's name: drawn as a filled silhouette, DrawControl), if any.
    public string? HoveredControl { get; set; }

    /// The cab ridden in's controls, once its model's made (none outside the cab view).
    public Controls? CabControls => Cab is var (_, model) ? KitOf(model, CabBody, [])?.Controls : null;

    /// Where a lever of the cab ridden in turns about, from its body's origin (in its body's own axes).
    public Vector3 PivotOf(Controls.Lever lever)
    {
        if (Cab is not var (_, model) || KitOf(model, CabBody, []) is not { } kit)
            return Vector3.Zero;
        var o = kit.Origins.GetValueOrDefault(lever.Node) - kit.Origins.GetValueOrDefault("Body");
        return new Vector3(o.X, o.Y, o.Z);
    }

    /// The lever of the cab ridden in that a ray meets first (from and way in its body's own axes, from its body's origin), as each is
    /// set, and how far along the ray; none if it meets none.
    public (Controls.Lever Lever, float Along)? ControlUnder(Vector3 from, Vector3 way)
    {
        if (Cab is not var (_, model) || KitOf(model, CabBody, []) is not { Controls: { } controls } kit)
            return null;
        (Controls.Lever, float)? best = null;
        foreach (var lever in controls.Levers)
        {
            if (!kit.Hits.TryGetValue(lever.Node, out var hits))
                continue;
            var back = Quaternion.Conjugate(Controls.Turn(lever, LeverValue(lever)));
            var (start, dir) = (Vector3.Transform(from - PivotOf(lever) - Controls.Slide(lever, LeverValue(lever)), back), Vector3.Transform(way, back));
            var (positions, indices) = hits;
            for (var k = 0; k + 2 < indices.Length; k += 3)
                if (Meets(start, dir, Of(positions[indices[k]]), Of(positions[indices[k + 1]]), Of(positions[indices[k + 2]])) is { } along
                    && (best is null || along < best.Value.Item2))
                    best = (lever, along);
        }

        return best;
    }

    /// How far along a ray it meets a triangle (either face), if it does.
    private static float? Meets(Vector3 from, Vector3 way, Vector3 a, Vector3 b, Vector3 c)
    {
        var (ab, ac) = (b - a, c - a);
        var p = Vector3.Cross(way, ac);
        var det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-12f)
            return null;
        var t = from - a;
        var u = Vector3.Dot(t, p) / det;
        if (u < 0f || u > 1f)
            return null;
        var q = Vector3.Cross(t, ab);
        var v = Vector3.Dot(way, q) / det;
        if (v < 0f || u + v > 1f)
            return null;
        var along = Vector3.Dot(ac, q) / det;
        return along > 0f ? along : null;
    }

    /// Draws the hovered control (HoveredControl: a lever's, or a part that opens, its grab) of the cab ridden in alone for its outline's
    /// mask, as DrawSilhouette draws a vehicle.
    public (float3 Min, float3 Max)? DrawControl(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        if (HoveredControl is not { } name || Cab is not var (cabKey, _) || _poses.FirstOrDefault(p => p.Key == cabKey) is not { } pose)
            return null;
        var wanted = CabControls is { } controls && Array.FindIndex(controls.Levers, l => l.Name == name) is var index and >= 0 ? ControlKeys + index
            : CabOpens is { } opens && Array.FindIndex(opens.Parts, p => p.Name == name) is var part and >= 0 ? OpenKeys + part * 2 + (opens.Parts[part].Grab is null ? 0 : 1)
            : -1;
        if (wanted < 0)
            return null;
        foreach (var (pieces, offset, turn, _, _, key, _) in Placed([pose], origin, cx, cy, cz, (_, _) => true))
        {
            if (key.Item2 != wanted)
                continue;
            push(offset, turn);
            foreach (var piece in pieces)
                piece.Draw(cmd);
            var at = new float3(offset.X, offset.Y, offset.Z);
            return (at, at);
        }

        return null;
    }

    // --- What's hung on a train's last coupler (EndDevice). ---

    private static readonly string EotModel = DeviceModel("EOT/ATX/LOD0/eot_atx.glb"), FlagModel = DeviceModel("EOT/Flag/LOD0/flag.glb");

    private static string DeviceModel(string path) => Path.Combine(VehicleLibrary.Folder, path);

    /// Their parts' keys (a vehicle's other parts' are well under it).
    private const int DeviceKeys = 900000, LoadKeys = 920000;

    /// How far out along its coupler a device hangs (metres: its knuckle), where the EOT's light is on its model (a little behind its lens), how far
    /// and bright it lights, and how often it flashes (a second) and for how much of that.
    private const float HungAt = 0.42f, EotReach = 10f, EotPower = 120f, EotFlashes = 1f, EotOn = 0.3f;
    private static readonly float3 EotLight = new(-0.294f, 0.56f, -0.02f);

    private static bool EotFlash => RailWerkz.Core.Time.Time.Now * EotFlashes % 1.0 < EotOn;

    /// How brightly an EOT's lens is lit now: it flashes day and night.
    private static float EotLit => EotFlash ? 1f : 0f;

    /// What's hung on a vehicle's couplers: its model, the coupler it's on, and whether that's the vehicle's own front one.
    private static IEnumerable<(string Model, PartPose Coupler, bool Front)> Devices(VehiclePose pose)
    {
        static string ModelOf(EndDevice device) => device == EndDevice.Eot ? EotModel : FlagModel;
        if (pose.FrontDevice != EndDevice.None)
            yield return (ModelOf(pose.FrontDevice), pose.FrontCoupler, true);
        if (pose.RearDevice != EndDevice.None)
            yield return (ModelOf(pose.RearDevice), pose.RearCoupler, false);
    }

    /// Where a device hung on a coupler is, and how it's turned (its model's back, -z, out the way the coupler points).
    private static ((double X, double Y, double Z) At, Quaternion Turn) HungOn(PartPose coupler)
    {
        var outward = Vector3.Transform(Vector3.UnitZ, coupler.Turn) * HungAt;
        return ((coupler.At.X + outward.X, coupler.At.Y + outward.Y, coupler.At.Z + outward.Z), coupler.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
    }

    /// Draws them but their glass, with vehicle.frag's pipeline bound (its layout's set 0 each material's maps; push each part's PartPush:
    /// where it is, its lenses' glow, and how it's moved since last frame, kept as it's drawn); or (glass) only their glass, with
    /// vehicle_glass.frag's.
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<PartPush> push,
        bool glass = false)
    {
        var cab = Cab?.Key;
        foreach (var (pieces, offset, turn, lights, number, key, glyph) in Placed(origin, cx, cy, cz, view.Sees))
        {
            if (!pieces.Exists(p => p.Glass == glass))
                continue;
            var at = (cx + offset.X, cy + offset.Y, cz + offset.Z);
            var distance = MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z);
            var (was, before) = _before.TryGetValue(key, out var then) ? then : (at, turn);
            if (!glass)
                _now[key] = (at, turn);
            var moved = new float3((float)(was.Item1 - at.Item1), (float)(was.Item2 - at.Item2), (float)(was.Item3 - at.Item3));
            var lit = Glow(lights);
            var pushed = ((float2, float2, bool)?)null;
            foreach (var piece in pieces)
                if (piece.Glass == glass)
                {
                    var (glow, shown) = (piece.Lens ? lit : default, piece.Number ? number : default);
                    if (pushed != (glow, shown, piece.Screen))
                    {
                        // (None on the engine ridden in, seen from its cab: its interior's faces would take the roof's and the nose's.)
                        push(new PartPush(offset, turn, glow, moved, before, shown, piece.Screen ? 1f : 0f, glyph, key.Item1 == cab ? default : SnowOf(key.Item1)));
                        pushed = (glow, shown, piece.Screen);
                    }

                    // (A live screen in the cab ridden in shows what's drawn on it, once it's been drawn.)
                    (piece.LiveMaps is { } live && key.Item1 == cab && piece.Live!.Drawn ? live : piece.Maps).Bind(cmd, layout);
                    // (The cab ridden in whole: its parts' origins lie metres off, its controls and bolts within reach.)
                    if (key.Item1 == cab)
                        piece.Draw(cmd);
                    else
                        piece.Draw(cmd, distance, PixelAngle);
                }
        }
    }

    /// How a vehicle's lenses glow, as vehicle.frag takes it: its front headlight's, and its rear's plus 2 where its left ditch light's lit
    /// and 4 where its right's is.
    private static float2 Glow(VehicleLights lights) => new(lights.Front, lights.Rear + (lights.Left > 0f ? 2f : 0f) + (lights.Right > 0f ? 4f : 0f));

    /// Every lit lamp of the vehicles drawn (the world's metres, from the terrain's origin tile, as the camera's): each a little ahead of
    /// its node, its beam along its end's way, tipped down (a ditch light's turned out a little to its side too), lit on its own switch,
    /// as its kind's set (Settings.LocoLamps).
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        static float Cosine(float degrees) => MathF.Cos(degrees * MathF.PI / 180f);
        var unset = new RailWerkz.Core.Settings.LocoLamps();
        // (Each EOT's light, while it's flashed: what it lights shows only once it's dark, as the lamps' that aren't a train's own does.)
        if (EotFlash)
            foreach (var pose in _poses)
                foreach (var (model, coupler, _) in Devices(pose))
                {
                    if (model != EotModel || pose.Key == GhostKey || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain))
                        continue;
                    var (hung, turn) = HungOn(coupler);
                    var place = Vector3.Transform(new Vector3(EotLight.X, EotLight.Y, EotLight.Z), turn);
                    var back = Vector3.Transform(-Vector3.UnitZ, turn);
                    yield return new Lamp(hung.X - ox + place.X, hung.Y + place.Y, hung.Z - oz + place.Z, new float3(back.X, back.Y, back.Z), EotReach,
                        new float3(1f, 0.03f, 0.02f) * EotPower, Cosine(25f), Cosine(80f), Cosine(80f), default,
                        Far: new FarLight(4000f, 0.05f, 0.5f, Cosine(25f), Cosine(80f)));
                }

        foreach (var pose in _poses)
        {
            if (!pose.Lights.Any || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain) || !_kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var kit) || kit is null)
                continue;
            var lamps = RailWerkz.Core.Settings.Settings.Current.LocoLamps.GetValueOrDefault(pose.Vehicle) ?? unset;
            foreach (var (kind, at) in kit.Lamps)
            {
                var front = at.Z > 0f;
                var level = kind == LampKind.Ditch ? (front ? (at.X < 0f ? pose.Lights.Left : pose.Lights.Right) : 0f) : front ? pose.Lights.Front : pose.Lights.Rear;
                if (level <= 0f)
                    continue;
                var lamp = kind == LampKind.Ditch ? lamps.Ditch : lamps.Headlight;
                var way = front ? 1f : -1f;
                var down = MathF.Tan(lamp.Down * MathF.PI / 180f);
                var aim = kind == LampKind.Ditch ? new Vector3(MathF.Sign(at.X) * DitchOut, -down, way) : new Vector3(0f, -down, way);
                var facing = Vector3.Normalize(Vector3.Transform(aim, pose.Body.Turn));
                var place = Vector3.Transform(new Vector3(at.X, at.Y, at.Z + LampAhead * way), pose.Body.Turn);
                yield return new Lamp(pose.Body.At.X - ox + place.X, pose.Body.At.Y + place.Y, pose.Body.At.Z - oz + place.Z, new float3(facing.X, facing.Y, facing.Z),
                    lamp.Range, LocalLights.ColourOf(lamp.Kelvin) * (lamp.Power * level), Cosine(lamp.Inner), Cosine(lamp.Outer), Cosine(lamp.Outer), default, Own: true,
                    Far: new FarLight(FarLight.ViewDistance, 0.1f, (kind == LampKind.Ditch ? 1f : 1.5f) * MathF.Sqrt(level), Cosine(12f), Cosine(75f), Day: true));
            }
        }
    }

    /// Every exhaust stack of the engines drawn (their models made): where its mouth is (the route's metres), and its engine.
    public IEnumerable<ExhaustStack> Stacks()
    {
        foreach (var pose in _poses)
        {
            if (pose.Engine is not { } engine || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain)
                || !_kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var kit) || kit is null)
                continue;
            var turn = pose.Body.Turn;
            var along = Vector3.Transform(Vector3.UnitZ, turn);
            var across = Vector3.Transform(Vector3.UnitX, turn);
            for (var k = 0; k < kit.Stacks.Count; k++)
            {
                var at = Vector3.Transform(new Vector3(kit.Stacks[k].X, kit.Stacks[k].Y, kit.Stacks[k].Z), turn);
                yield return new ExhaustStack(pose.Key * StacksPerVehicle + k, (pose.Body.At.X + at.X, pose.Body.At.Y + at.Y, pose.Body.At.Z + at.Z),
                    new float3(along.X, along.Y, along.Z), new float3(across.X, across.Y, across.Z), engine);
            }
        }
    }

    /// Each vehicle ploughing through snow at its leading end (Snow): where its end is, which way it's going and across it, how fast and
    /// how deep the snow is.
    public IEnumerable<SnowSpray> Sprays()
    {
        foreach (var pose in _poses)
        {
            var (depth, speed) = (pose.Snow.X, pose.Snow.Y);
            if (depth < 0.03f || MathF.Abs(speed) < 0.5f || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain))
                continue;
            var end = speed > 0f ? pose.FrontCoupler.At : pose.RearCoupler.At;
            var along = Vector3.Transform(Vector3.UnitZ, pose.Body.Turn) * MathF.Sign(speed);
            var across = Vector3.Transform(Vector3.UnitX, pose.Body.Turn);
            // (Its body for the bow wave round it: its model's outline, or a road engine's (the loading gauge's) till that's read.)
            var (front, rear) = (pose.FrontCoupler.At, pose.RearCoupler.At);
            var length = (float)Math.Sqrt((front.X - rear.X) * (front.X - rear.X) + (front.Z - rear.Z) * (front.Z - rear.Z));
            var kit = _kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var k) ? k : null;
            var halfWidth = kit is { HalfWidth: > 0.8f and < 2.5f } ? kit.HalfWidth : 1.6f;
            var roof = kit is { Top: > 1f } ? (float)(pose.Body.At.Y + kit.Top - (end.Y - 0.6)) : 4.4f;
            yield return new SnowSpray(pose.Key, (end.X, end.Y - 0.6, end.Z), new float3(along.X, along.Y, along.Z), new float3(across.X, across.Y, across.Z),
                MathF.Abs(speed), depth, halfWidth, Math.Clamp(roof, 2f, 6f), Math.Max(length, 5f));
        }
    }

    /// Every vehicle running through lying snow near the camera (within DustReach of it: the route's origin tile given, the camera's
    /// metres), for the powder kicked up round its underside (Exhaust.Dust): the middle of its underside over the rails, which way it's
    /// going and across it, how long it is, how fast it's going and how deep the snow is.
    public IEnumerable<SnowDust> Dusts(Tile origin, double cx, double cz)
    {
        var depth = Weather.Now.SnowDepth;
        if (depth < 0.03f)
            yield break;
        foreach (var pose in _poses)
        {
            if (pose.Key == GhostKey || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain) || !_snowOn.TryGetValue(pose.Key, out var snow) || snow.Speed < 2f)
                continue;
            var (x, z) = (pose.Body.At.X - origin.I * Tiles.Size - cx, pose.Body.At.Z + origin.J * Tiles.Size - cz);
            if (x * x + z * z > DustReach * DustReach)
                continue;
            var across = Vector3.Transform(Vector3.UnitX, pose.Body.Turn);
            var (front, rear) = (pose.FrontCoupler.At, pose.RearCoupler.At);
            var length = (float)Math.Sqrt((front.X - rear.X) * (front.X - rear.X) + (front.Z - rear.Z) * (front.Z - rear.Z));
            yield return new SnowDust(pose.Key, ((front.X + rear.X) * 0.5, (front.Y + rear.Y) * 0.5 - 0.6, (front.Z + rear.Z) * 0.5), snow.Going,
                new float3(across.X, across.Y, across.Z), length, snow.Speed, depth);
        }
    }

    /// How far from the camera vehicles kick up snow dust (metres).
    private const float DustReach = 500f;

    /// Every vehicle near the camera (within WakeReach of it: the route's origin tile given, the camera's metres) going fast enough to stir
    /// the air (WakeFrom), for the plants it pushes and the leaves it lifts (TrainWake): its ends as it's going, which way, how fast, and
    /// whether it's the last of its train that way. (Its speed as Snowfall measured it, last frame.)
    public List<TrainWake> Wakes(Tile origin, double cx, double cz)
    {
        var wakes = new List<TrainWake>();
        // (Each train's last vehicle: the one whose trailing end's furthest back along the way its first one seen is going, measured from that one.)
        var last = new Dictionary<long, (int Index, double Back, (double X, double Z) From, float3 Going)>();
        foreach (var pose in _poses)
        {
            if (pose.Key == GhostKey || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain) || !_snowOn.TryGetValue(pose.Key, out var moving)
                || moving.Speed < WakeFrom)
                continue;
            var (x, z) = (pose.Body.At.X - origin.I * Tiles.Size - cx, pose.Body.At.Z + origin.J * Tiles.Size - cz);
            if (x * x + z * z > WakeReach * WakeReach)
                continue;
            var (front, rear) = (pose.FrontCoupler.At, pose.RearCoupler.At);
            var going = moving.Going;
            var (lead, trail) = (front.X - rear.X) * going.X + (front.Z - rear.Z) * going.Z >= 0.0 ? (front, rear) : (rear, front);
            var train = pose.Key / TrainPoses.KeysPerTrain;
            if (!last.TryGetValue(train, out var known))
                last[train] = known = (wakes.Count, 0.0, (trail.X, trail.Z), going);
            var back = (trail.X - known.From.X) * known.Going.X + (trail.Z - known.From.Z) * known.Going.Z;
            if (back <= known.Back)
                last[train] = (wakes.Count, back, known.From, known.Going);
            wakes.Add(new TrainWake(lead, trail, going, moving.Speed, false));
        }

        foreach (var (index, _, _, _) in last.Values)
            wakes[index] = wakes[index] with { Last = true };
        return wakes;
    }

    /// How far each locomotive's wheels have turned past rolling (radians, a turn at most: VehiclePose.Traction's spin, run on frame by
    /// frame; kept once they catch again, so they don't jump back).
    private readonly Dictionary<long, double> _spun = [];

    /// Its wheels run on dt seconds past rolling while they spin; vehicles gone let go.
    private void Spin(float dt)
    {
        var seen = new HashSet<long>();
        foreach (var pose in _poses)
        {
            seen.Add(pose.Key);
            if (pose.Traction.W != 0f)
                _spun[pose.Key] = (_spun.GetValueOrDefault(pose.Key) + pose.Traction.W * dt) % (2.0 * Math.PI);
        }

        foreach (var key in _spun.Keys.Where(k => !seen.Contains(k)).ToList())
            _spun.Remove(key);
    }

    /// Every wheel near the camera (within ContactReach of it: the route's origin tile given, the camera's metres) of a locomotive whose
    /// wheels are spinning or that's sanding (VehiclePose.Traction), where it meets each rail, for the sparks and sand there (RailEffects).
    /// Its wheels where its model has them (its own wheelsets, or its trucks' axles), on the railhead under each.
    public List<WheelContact> Contacts(Tile origin, double cx, double cz)
    {
        var contacts = new List<WheelContact>();
        foreach (var pose in _poses)
        {
            var (slip, sanding, allTrucks) = (pose.Traction.X, pose.Traction.Y > 0f, pose.Traction.Y >= 0.999f);
            if (slip < 0.02f && !sanding || pose.Key == GhostKey || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain))
                continue;
            var (x, z) = (pose.Body.At.X - origin.I * Tiles.Size - cx, pose.Body.At.Z + origin.J * Tiles.Size - cz);
            if (x * x + z * z > ContactReach * ContactReach)
                continue;
            // (The way its motors drive its wheels along it (a unit turned round in a consist driving as the lead does), else, coasting,
            // the way it's going, else the way it faces.)
            var moving = _snowOn.TryGetValue(pose.Key, out var m) && m.Speed > 0.3f ? m.Going * m.Speed : default;
            var facing = Vector3.Transform(Vector3.UnitZ, pose.Body.Turn);
            var way = pose.Traction.Z != 0f ? new float3(facing.X, facing.Y, facing.Z) * pose.Traction.Z
                : m is { Speed: > 0.3f } ? m.Going : new float3(facing.X, facing.Y, facing.Z);
            var body = _kits.TryGetValue(KeyOf(pose.Model, pose.Hide), out var bk) ? bk : null;
            var truck = pose.Trucks is { } trucks && _kits.TryGetValue(KeyOf(trucks, []), out var tk) ? tk : null;
            // (Its sanders: ahead of each truck's leading wheels the way it's driving (or going), as a North American diesel's sand
            // valves feed the forward or the reverse traps; its lead truck sand alone, its leading truck's.)
            var leadingTruck = Leading(pose.FrontTruck.At, pose.RearTruck.At, way);
            foreach (var front in (ReadOnlySpan<bool>)[true, false])
            {
                var at = front ? pose.FrontTruck : pose.RearTruck;
                var sands = sanding && (allTrucks || front == leadingTruck);
                var axles = new List<float3>();
                if (body is { Wheelsets.Count: > 0 })
                    axles.AddRange(body.Wheelsets.Where(w => w.Front == front).Select(w => w.At));
                else if (truck is not null)
                    foreach (var axle in Axles)
                        if (truck.Origins.TryGetValue(axle, out var o))
                            axles.Add(o);
                if (axles.Count == 0)
                    axles.Add(default);
                // (Its sanders at each end of the truck: ahead of its leading wheels, the way it's going, and behind its trailing ones.)
                var ahead = axles.Select(a => Vector3.Transform(new Vector3(a.X, 0f, a.Z), at.Turn)).ToList();
                var (lead, trail) = (0, 0);
                for (var k = 1; k < ahead.Count; k++)
                {
                    var along = ahead[k].X * way.X + ahead[k].Z * way.Z;
                    if (along > ahead[lead].X * way.X + ahead[lead].Z * way.Z)
                        lead = k;
                    if (along < ahead[trail].X * way.X + ahead[trail].Z * way.Z)
                        trail = k;
                }
                var across = Vector3.Transform(Vector3.UnitX, at.Turn);
                for (var k = 0; k < ahead.Count; k++)
                {
                    var p = ahead[k];
                    foreach (var side in (ReadOnlySpan<float>)[-RailHalfGauge, RailHalfGauge])
                        contacts.Add(new WheelContact((at.At.X + p.X + across.X * side, at.At.Y + p.Y + across.Y * side, at.At.Z + p.Z + across.Z * side),
                            way, new float3(across.X, across.Y, across.Z) * MathF.Sign(side), moving, slip, !sands ? 0f : k == lead ? 1f : k == trail ? -1f : 0f));
                }
            }
        }

        return contacts;
    }

    /// Whether a vehicle's front truck leads it, going a way (its two trucks' places).
    private static bool Leading((double X, double Y, double Z) front, (double X, double Y, double Z) rear, float3 way) =>
        (front.X - rear.X) * way.X + (front.Y - rear.Y) * way.Y + (front.Z - rear.Z) * way.Z >= 0.0;

    /// How far from the camera wheels throw sparks and sand (metres), and half the rails' gauge between their heads' middles (metres).
    private const float ContactReach = 250f, RailHalfGauge = 0.7525f;

    /// How fast a vehicle has to go to stir the air at all (metres a second, under TrainLeaves' and plant_wind.glsl's least), and how far
    /// from the camera it's looked at (metres).
    private const float WakeFrom = 8f, WakeReach = 400f;

    /// A stack's key: its vehicle's times this, plus its place among the vehicle's stacks.
    private const long StacksPerVehicle = 8;

    /// Draws them into the sun's shadows, those that could shade the cascade (with their casters' pipeline bound): their glass too, as
    /// a cab's windows and the dark cab behind them stop most of the sun (left out, the sun shone through a hollow cab wherever its
    /// windows lined up with it, patches of light on the ground in its shadow at some angles and not others). Its number faces cast none
    /// (they'd shade as whole faces, digits or not).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float4, Quaternion> push)
    {
        var cab = Cab?.Key;
        foreach (var (pieces, offset, turn, _, _, key, glyph) in Placed(origin, cx, cy, cz, inCascade))
        {
            // (A readout's digits cast none: a blank one's quad would shade whole.)
            if (glyph > 0f)
                continue;
            push(offset, turn);
            var distance = MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z);
            foreach (var piece in pieces)
                if (!piece.Number)
                {
                    // (The cab ridden in casts whole, as it's drawn: its controls' shadows fall on themselves, close.)
                    if (key.Item1 == cab)
                        piece.Draw(cmd);
                    else
                        piece.Draw(cmd, distance, PixelAngle * ShadowSlack);
                }
        }
    }

    /// Draws the cab ridden in alone into its own map of the sun's shadows (SunShadows.CabCasters), whole, with their casters' pipeline
    /// bound: its glass left out, so the sun comes in through its windows, their frames shading the desk and floor; its number faces and
    /// its readouts' digits cast none, as in DrawCasters. Nothing outside the cab view.
    public void DrawCabCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        if (Cab is not var (cabKey, _) || _poses.FirstOrDefault(p => p.Key == cabKey) is not { } pose)
            return;
        foreach (var (pieces, offset, turn, _, _, _, glyph) in Placed([pose], origin, cx, cy, cz, (_, _) => true))
        {
            if (glyph > 0f)
                continue;
            push(offset, turn);
            foreach (var piece in pieces)
                if (!piece.Number && !piece.Glass)
                    piece.Draw(cmd);
        }
    }

    /// Draws one vehicle (by its key: VehiclePose.Key) whole, each part pushed as it's drawn (its origin from the camera, w how much of
    /// its height it keeps, and its turn), for its outline's mask (VehicleOutline); with the mask's pipeline bound. Where its parts'
    /// origins lie from the camera, least and most (none, if it wasn't drawn).
    public (float3 Min, float3 Max)? DrawSilhouette(CommandBuffer cmd, long vehicle, Tile origin, double cx, double cy, double cz, Action<float4, Quaternion> push)
    {
        (float3 Min, float3 Max)? bounds = null;
        var poses = vehicle == GhostKey ? Ghost is { } ghost ? [ghost] : [] : _poses;
        foreach (var (pieces, offset, turn, _, _, key, glyph) in Placed(poses, origin, cx, cy, cz, (_, _) => true))
        {
            if (key.Item1 != vehicle || glyph > 0f)
                continue;
            push(offset, turn);
            foreach (var piece in pieces)
                if (!piece.Number)
                    piece.Draw(cmd);
            var at = new float3(offset.X, offset.Y, offset.Z);
            bounds = bounds is var (min, max) ? (float3.Min(min, at), float3.Max(max, at)) : (at, at);
        }

        return bounds;
    }

    /// Draws coupler heads alone (each a vehicle's, by its key, and which of its own ends: rear or front) for their outline's mask, as
    /// DrawSilhouette draws a vehicle.
    public (float3 Min, float3 Max)? DrawCouplers(CommandBuffer cmd, IReadOnlyList<(long Vehicle, bool Rear)> heads, Tile origin, double cx, double cy, double cz,
        Action<float4, Quaternion> push)
    {
        (float3 Min, float3 Max)? bounds = null;
        foreach (var (vehicle, rear) in heads)
        {
            if (_poses.FirstOrDefault(p => p.Key == vehicle) is not { } pose || _waiting.Contains(pose.Key / TrainPoses.KeysPerTrain)
                || KitOf(pose.CouplerAt(rear), _ => false, [], whole: true) is not { } kit || !kit.Parts.TryGetValue("Whole", out var pieces))
                continue;
            var place = rear ? pose.RearCoupler : pose.FrontCoupler;
            var at = new float3((float)(place.At.X - origin.I * Tiles.Size - cx), (float)(place.At.Y - cy), (float)(place.At.Z + origin.J * Tiles.Size - cz));
            push(new float4(at, 1f), place.Turn);
            foreach (var piece in pieces)
                piece.Draw(cmd);
            bounds = bounds is var (min, max) ? (float3.Min(min, at), float3.Max(max, at)) : (at, at);
        }

        return bounds;
    }

    /// Every kit let go (and what's being read with them).
    private void Unload()
    {
        foreach (var kit in _kits.Values.Concat(_made.Values).Append(_making?.Kit).OfType<Kit>())
            foreach (var piece in kit.Parts.Values.SelectMany(p => p))
                piece.Mesh.Dispose();
        foreach (var binding in _bindings)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _making = null;
        _made.Clear();
        _kits.Clear();
        _bindings.Clear();
        _images.Clear();
    }

    public void Dispose()
    {
        Unload();
        _ptc?.Dispose();
        _ifd1?.Dispose();
        _ifd2?.Dispose();
        _speedo?.Dispose();
    }
}
