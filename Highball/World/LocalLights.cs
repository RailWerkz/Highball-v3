using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.Numerics;
using RailWerkz.Core.IO;
using RailWerkz.Vulkan;

namespace Highball.World;

/// One lamp in the world (the world's metres, as the camera's): where it is, the way it points, how far its light reaches, its light a
/// metre away (as the sun's light's measured), and its beam: where it starts to fade, where it ends, and where it ends on its pole's
/// side (cosines of their angles off the way it points; Street -1 for all round), which way, level, its pole is, and whether it's on its
/// own switch (a train's headlight: lit day and night, not only as the sun goes down). Always: left on day and night too, but no train's
/// (a building's, inside). Room: the room it hangs in, whose walls its light stops at (its least and most across and along, from the lamp:
/// x, z, x, z), and Across the way across it (level, unit; none: no room). Far: how it's seen from far off, if it is (FarLights); one
/// with no Range is only that, lighting nothing.
public readonly record struct Lamp(double X, double Y, double Z, float3 Facing, float Range, float3 Light, float Inner, float Street, float Pole, float2 Back,
    bool Own = false, bool Glares = true, bool Always = false, float4 Room = default, float2 Across = default,
    FarLight Far = default)
{
    /// Where its beam ends furthest out, whichever side.
    public float Outer => Street <= -0.99f ? -1f : MathF.Min(Street, Pole);

    /// Whether it's lit whatever the hour.
    public bool Lit => Own || Always;
}

/// The lamps lighting what's drawn (lights.glsl): each frame those near enough and in view, sorted by how far ahead they reach from,
/// the depth ahead cut into bands each saying which run of them reaches into it, and (lights_cull.comp, on the GPU) the screen cut
/// into cells each with a bit for every lamp reaching it. A pixel looks only at the lamps both say can reach it: thousands of lamps
/// cost no more than the few that light any one place. Lamps come on as the sun goes down.
public sealed unsafe class LocalLights : IDisposable
{
    /// The most lamps lit at once, the depth bands, how far ahead they reach (metres: as far as the buildings and
    /// poles they stand on are drawn; their light fades out over the last FadesOver of it), and a cell's size (pixels; more at very wide
    /// screens, so the cells' bits fit MaxCells).
    public const int MaxLights = 2048;
    private const int Bands = 2048, MaxCells = 32400, Words = MaxLights / 32;
    private const float Reach = 2500f, FadesOver = 300f, CellPixels = 32f;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuLight
    {
        public float4 PlaceRange;
        public float4 LightOuter;
        public float4 FacingInner;
        public float4 Sides;
        public float4 Shadowed;
        public float4 Room;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4 Forward, Right, Up, Measures, Counts, Screen;
    }

    private readonly BufferEx _uniforms, _lights, _bands, _cells;
    private readonly VkDescriptorPool _pool;
    private readonly VkPipelineLayout _computeLayout;
    private readonly VkPipeline _cull;
    private static VkDescriptorSetLayout _setLayout;
    private readonly GpuLight[] _gpu = new GpuLight[MaxLights];
    private readonly uint[] _bandRuns = new uint[Bands];
    private readonly List<(Lamp Lamp, float Ahead, float3 Centre, float Radius)> _visible = [];

    /// The set the shaders read the lamps through.
    public VkDescriptorSet Set { get; }

    /// The lamps picked this frame to cut their beams (LampShadow), in their layers' order: where each is relative to the camera, the way
    /// it points, its beam's edge (cosine) and its reach. The Lamp shadows setting says how many: the nearest headlights first (a train's
    /// own, the beams that matter most), then the nearest other spotlights (yard towers). Each keeps the layer it had last frame where it
    /// can, so its shadow there can be kept (SunShadows.RenderLamps).
    public List<(float3 Place, float3 Facing, float Edge, float Range)> Shadowed { get; } = [];

    /// Where in the world (the camera's metres) the lamp each shadow layer was last given is, and the frame's picks, the layer each takes
    /// and which layers are taken.
    private readonly (double X, double Y, double Z)?[] _layerHeld = new (double, double, double)?[SunShadows.MostLampShadows];
    private readonly List<int> _picked = [];
    private readonly int[] _pickedLayer = new int[SunShadows.MostLampShadows];
    private readonly bool[] _layerTaken = new bool[SunShadows.MostLampShadows];

    /// A train's own lamps first, then the nearest (in the order they were found where that's even), as the picks are sorted.
    private readonly Comparison<int> _nearestFirst;

    /// The lamps shining at the camera brightly enough to glare (Flare): each from the camera, and its light reaching the eye (as the sun's
    /// is measured: its light a metre away, as much of its beam as points at the eye, over its distance squared), coming up from nothing as
    /// it gets bright enough; the brightest first.
    public List<(float3 Place, float3 Light)> Glaring { get; } = [];

    /// The most lamps that glare at once, and how bright one must be at the eye to.
    public const int MostGlaring = 24;
    private const float GlaresFrom = 0.02f;
    private readonly Dictionary<int, int> _shadowLayer = [];
    private static readonly int[] ShadowCounts = [0, 2, 4, 8];

    /// How near (metres, each way) a lamp has to be to where a layer's last was to be taken for the same lamp.
    private const double SameLamp = 1e-3;

    /// The lamps whose beams in the air LampBeams works out for each pixel (their places in the lamps' list this frame): at most
    /// MostBeams, spotlights whose beam's edge is within BeamsFrom of the way they point (cosine), a train's own headlights first.
    public List<int> Beams { get; } = [];

    public const int MostBeams = 8;
    private const float BeamsFrom = 0.3f;
    private readonly HashSet<int> _inBeams = [];

    /// How many lamps were lit last frame.
    public int Lit { get; private set; }

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var bindings = stackalloc VkDescriptorSetLayoutBinding[4];
            const VkShaderStageFlags stages = VkShaderStageFlags.FragmentBit | VkShaderStageFlags.ComputeBit;
            bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = stages };
            for (var i = 1; i < 4; i++)
                bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = stages };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 4, Bindings = bindings };
            _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
            return _setLayout;
        }
    }

    public LocalLights()
    {
        const VkBufferUsageFlags storage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit;
        _uniforms = Buffers.Create(sizeof(Uniforms), VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "lights.uniforms");
        _lights = Buffers.Create(MaxLights * sizeof(GpuLight), storage, MemoryPreference.PreferGpu, "lights.list");
        _bands = Buffers.Create(Bands * 4L, storage, MemoryPreference.PreferGpu, "lights.bands");
        _cells = Buffers.Create((long)MaxCells * Words * 4, storage, MemoryPreference.PreferGpu, "lights.cells");

        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var uniformInfo = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        var lightsInfo = new VkDescriptorBufferInfo { Buffer = _lights.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(MaxLights * sizeof(GpuLight)) };
        var bandsInfo = new VkDescriptorBufferInfo { Buffer = _bands.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(Bands * 4L) };
        var cellsInfo = new VkDescriptorBufferInfo { Buffer = _cells.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)MaxCells * Words * 4) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &uniformInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &lightsInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &bandsInfo },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &cellsInfo },
        ], []);

        _computeLayout = Pipelines.Layout(0, SetLayout);
        using var cull = Shader.Load("lights_cull.comp");
        _cull = Pipelines.CreateCompute(cull, _computeLayout);

        _nearestFirst = (a, b) =>
        {
            var (ka, kb) = (NearKey(a), NearKey(b));
            var order = ka.CompareTo(kb);
            return order != 0 ? order : a.CompareTo(b);
        };
    }

    private float NearKey(int i) => (_visible[i].Lamp.Own ? 0f : 1e6f) + Dot(_visible[i].Centre, _visible[i].Centre);

    /// The visible spotlights whose beam's edge is past a cosine put in _picked: a train's own first, then the nearest, at most so many.
    private void Pick(float outerOver, int most)
    {
        _picked.Clear();
        for (var i = 0; i < _visible.Count; i++)
            if (_visible[i].Lamp.Outer > outerOver)
                _picked.Add(i);
        _picked.Sort(_nearestFirst);
        if (_picked.Count > most)
            _picked.RemoveRange(most, _picked.Count - most);
    }

    /// How much lamps are on, by the way to the sun itself (not the moon, that lights the night): as a photocell switches them, on as
    /// the sun comes down to the Lamp switch setting's height (three degrees over the horizon by default, some quarter hour before it
    /// sets), off as it climbs back past it after sunrise, fading over a degree.
    public static float LampsOn(float3 sun)
    {
        var at = MathF.Sin(RailWerkz.Core.Settings.Settings.Current.LampSwitchDegrees * MathF.PI / 180f);
        return 1f - SmoothStep(at - 0.009f, at + 0.009f, sun.Y);
    }

    /// How much of their light lamps throw (on what they light and into the air) for how bright the day is (1 at night): they're as
    /// bright as the night wants them (the eye adapted to the dark), many times the sun's own light near them, so in daylight a headlight
    /// would light the track and glow in the air as no real lamp does against the sun and sky lighting the same place. Less the brighter
    /// the day's light falling on the ground (sun and sky, as Sky's GroundLit takes it): a fiftieth at noon, a third or so at dusk, all of
    /// it once it's dark. (Their glare, seen straight on, is the Flare's, and stays.)
    public static float InDaylight(Sky sky)
    {
        var upward = sky.SunColor * MathF.Max(sky.SunDirection.Y, 0f) + sky.Zenith * 0.9f + sky.Horizon * 0.45f;
        var light = 0.2126f * upward.X + 0.7152f * upward.Y + 0.0722f * upward.Z;
        return 1f / (1f + DaylightDims * MathF.Max(light - NightLight, 0f));
    }

    /// The same for a building's lamps, inside it: far less, as no daylight falls where they shine but what comes in at the doors. (The bounced
    /// light in the rooms, IndoorLight, is taken by as much.)
    public static float Indoors(Sky sky) => 1f / (1f + (1f / InDaylight(sky) - 1f) * IndoorsDims);

    /// How much of the lamps' dimming by day those inside have.
    private const float IndoorsDims = 0.003f;

    /// How fast daylight dims the lamps, and the light of a night (moonlit) under which they're at full strength.
    private const float DaylightDims = 15f, NightLight = 0.02f;

    private static float SmoothStep(float a, float b, float x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// A lamp's reach as a sphere (its centre relative to a place): all round, or round its cone, as tight as a sphere can be.
    private static (float3 Centre, float Radius) Sphere(float3 place, float3 facing, float range, float outer)
    {
        if (outer <= -0.99f)
            return (place, range);
        if (outer < 0.70710678f)
            return outer > 0f ? (place + facing * (range * outer), range * MathF.Sqrt(1f - outer * outer)) : (place, range);
        var half = range / (2f * outer);
        return (place + facing * half, half);
    }

    /// The frame's lamps sorted, banded and uploaded, and the cells' bits worked out on the GPU. Outside any render pass, before the
    /// world's drawn; size the target's, in pixels. sky: the frame's, for where the sun is (lamps switching) and how bright the day is
    /// (InDaylight). far: given every lamp too, for those seen from far off. rooms: the buildings' rooms as laid out this frame, whose walls the lamps out of doors stop at.
    public void Upload(CommandBuffer cmd, Camera camera, int2 size, float aspect, Sky sky, IEnumerable<Lamp> lamps, in IndoorRooms rooms, FarLights far)
    {
        var sun = sky.RealSunDirection;
        var (daylight, indoors) = (InDaylight(sky), Indoors(sky));
        // (Nothing in flight still reading the last frame's while these are written.)
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.UniformReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);

        var on = LampsOn(sun);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var (forward, right, up) = (camera.Forward, camera.Right * (tanY * aspect), camera.Up * tanY);
        var cell = MathF.Max(CellPixels, MathF.Ceiling(MathF.Sqrt(size.X * (float)size.Y / MaxCells)));
        var (across, down) = ((int)MathF.Ceiling(size.X / cell), (int)MathF.Ceiling(size.Y / cell));

        // (In view and near enough: its sphere ahead of the camera, within the view's sides, and not past Reach.)
        _visible.Clear();
        {
            var (sideX, sideY) = (new float2(1f, tanY * aspect), new float2(1f, tanY));
            var (lengthX, lengthY) = (MathF.Sqrt(1f + sideX.Y * sideX.Y), MathF.Sqrt(1f + sideY.Y * sideY.Y));
            var (rightUnit, upUnit) = (camera.Right, camera.Up);
            foreach (var lamp in lamps)
            {
                var place = new float3((float)(lamp.X - camera.X), (float)(lamp.Y - camera.Y), (float)(lamp.Z - camera.Z));
                far.Add(lamp, place);
                if (lamp.Range <= 0f || !lamp.Lit && on <= 0f || Dot(place, place) >= Reach * Reach)
                    continue;
                var (centre, radius) = Sphere(place, lamp.Facing, lamp.Range, lamp.Outer);
                var ahead = Dot(centre, forward);
                if (ahead < -radius || ahead - radius > Reach)
                    continue;
                var (x, y) = (Dot(centre, rightUnit), Dot(centre, upUnit));
                if ((MathF.Abs(x) - ahead * sideX.Y) / lengthX > radius || (MathF.Abs(y) - ahead * sideY.Y) / lengthY > radius)
                    continue;
                _visible.Add((lamp with { X = place.X, Y = place.Y, Z = place.Z }, ahead - radius, centre, radius));
            }

            _visible.Sort((a, b) => a.Ahead.CompareTo(b.Ahead));
            if (_visible.Count > MaxLights)
                _visible.RemoveRange(MaxLights, _visible.Count - MaxLights);
        }

        // (The lamps glaring at the camera: in its beam, bright enough where it is.)
        Glaring.Clear();
        foreach (var (lamp, _, _, _) in _visible)
        {
            if (!lamp.Glares)
                continue;
            var place = new float3((float)lamp.X, (float)lamp.Y, (float)lamp.Z);
            var squared = MathF.Max(Dot(place, place), 1f);
            var toEye = place * (-1f / MathF.Max(MathF.Sqrt(Dot(place, place)), 1e-3f));
            var cos = Dot(lamp.Facing, toEye);
            var beam = lamp.Outer <= -0.99f ? 1f : Math.Clamp((cos - lamp.Outer) / MathF.Max(lamp.Inner - lamp.Outer, 1e-3f), 0f, 1f);
            var light = lamp.Light * ((lamp.Lit ? 1f : on) * beam * beam / squared);
            var bright = SmoothStep(GlaresFrom * 1.5f, GlaresFrom * 3f, light.X + light.Y + light.Z);
            if (bright > 0f)
                Glaring.Add((place, light * bright));
        }

        Glaring.Sort((a, b) => (b.Light.X + b.Light.Y + b.Light.Z).CompareTo(a.Light.X + a.Light.Y + a.Light.Z));

        // (The lamps that cut their beams: spotlights, headlights first, nearest first.)
        Shadowed.Clear();
        _shadowLayer.Clear();
        var shadows = ShadowCounts[Math.Clamp(RailWerkz.Core.Settings.Settings.Current.LampShadows, 0, ShadowCounts.Length - 1)];
        if (shadows > 0)
        {
            Pick(-0.99f, shadows);
            var count = _picked.Count;
            Array.Fill(_layerTaken, false);
            // (A lamp back in the layer it had, if that's among this frame's; the rest in the layers left, in the order they're picked.)
            for (var j = 0; j < count; j++)
            {
                _pickedLayer[j] = -1;
                var lamp = _visible[_picked[j]].Lamp;
                var (x, y, z) = (camera.X + (float)lamp.X, camera.Y + (float)lamp.Y, camera.Z + (float)lamp.Z);
                for (var s = 0; s < count; s++)
                {
                    if (_layerTaken[s] || _layerHeld[s] is not var (hx, hy, hz)
                        || Math.Max(Math.Max(Math.Abs(hx - x), Math.Abs(hy - y)), Math.Abs(hz - z)) > SameLamp)
                        continue;
                    (_pickedLayer[j], _layerTaken[s]) = (s, true);
                    break;
                }
            }

            for (var j = 0; j < count; j++)
            {
                if (_pickedLayer[j] >= 0)
                    continue;
                var s = Array.IndexOf(_layerTaken, false);
                (_pickedLayer[j], _layerTaken[s]) = (s, true);
            }

            for (var s = 0; s < count; s++)
                Shadowed.Add(default);
            for (var j = 0; j < count; j++)
            {
                var (i, s) = (_picked[j], _pickedLayer[j]);
                var lamp = _visible[i].Lamp;
                _shadowLayer[i] = s + 1;
                Shadowed[s] = (new float3((float)lamp.X, (float)lamp.Y, (float)lamp.Z), lamp.Facing, lamp.Outer, lamp.Range);
                _layerHeld[s] = (camera.X + (float)lamp.X, camera.Y + (float)lamp.Y, camera.Z + (float)lamp.Z);
            }
        }

        // (The lamps whose beams in the air are worked out for each pixel (LampBeams) while the air's lit at all: spotlights narrow
        // enough to make a beam, headlights first, nearest first, as the shadows' are picked; the froxels leave them out.)
        Beams.Clear();
        _inBeams.Clear();
        if (RailWerkz.Core.Settings.Settings.Current.VolumetricLights > 0)
        {
            Pick(BeamsFrom, MostBeams);
            foreach (var i in _picked)
            {
                Beams.Add(i);
                _inBeams.Add(i);
            }
        }

        // (Each band's first and last lamp reaching into it.)
        Array.Fill(_bandRuns, 0x0000FFFFu);
        var perMetre = Bands / Reach;
        for (var i = 0; i < _visible.Count; i++)
        {
            var (lamp, nearest, centre, radius) = _visible[i];
            var furthest = Dot(centre, forward) + radius;
            var (b0, b1) = (Math.Clamp((int)(MathF.Max(nearest, 0f) * perMetre), 0, Bands - 1), Math.Clamp((int)(furthest * perMetre), 0, Bands - 1));
            for (var b = b0; b <= b1; b++)
            {
                var run = _bandRuns[b];
                var (first, last) = (run & 0xFFFFu, run >> 16);
                _bandRuns[b] = first > last ? (uint)i | ((uint)i << 16) : Math.Min(first, (uint)i) | (Math.Max(last, (uint)i) << 16);
            }

            var fades = 1f - SmoothStep(Reach - FadesOver, Reach, MathF.Sqrt((float)(lamp.X * lamp.X + lamp.Y * lamp.Y + lamp.Z * lamp.Z)));
            _gpu[i] = new GpuLight
            {
                PlaceRange = new float4(new float3((float)lamp.X, (float)lamp.Y, (float)lamp.Z), lamp.Range),
                LightOuter = new float4(lamp.Light * (fades * (lamp.Lit ? 1f : on) * (lamp.Across == default ? daylight : indoors)), lamp.Outer),
                FacingInner = new float4(lamp.Facing, lamp.Inner),
                Sides = new float4(lamp.Back.X, lamp.Back.Y, lamp.Street, lamp.Pole),
                Shadowed = new float4(_shadowLayer.GetValueOrDefault(i), _inBeams.Contains(i) ? 1f : 0f, lamp.Across.X, lamp.Across.Y),
                Room = lamp.Across == default ? new float4(rooms.Reached(centre, radius), 0f, 0f, 0f) : lamp.Room,
            };
        }

        Lit = _visible.Count;
        var words = (Lit + 31) / 32;
        var uniforms = new Uniforms
        {
            Forward = new float4(forward, 0f), Right = new float4(right, 0f), Up = new float4(up, 0f),
            Measures = new float4(1f / cell, across, perMetre, Words),
            Counts = new float4(Lit, Bands, down, cell),
            Screen = new float4(size.X, size.Y, words, across * down),
        };
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)));
        if (Lit > 0)
        {
            var bytes = MemoryMarshal.AsBytes(_gpu.AsSpan(0, Lit));
            for (var offset = 0; offset < bytes.Length; offset += 65536)
                cmd.UpdateBuffer(_lights.VkBuffer, ByteSize.Of(offset), bytes.Slice(offset, Math.Min(65536, bytes.Length - offset)));
            cmd.UpdateBuffer(_bands.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(_bandRuns.AsSpan()));
        }

        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [written], [], []);
        if (Lit == 0)
            return;

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _cull);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _computeLayout, 0, [Set], []);
        cmd.Dispatch((across * down * words + 63) / 64, 1, 1);
        var culled = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [culled], [], []);
    }

    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// The lamps bound for what's drawn with a layout, at a set.
    public void Bind(CommandBuffer cmd, VkPipelineLayout layout, int set) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, set, [Set], []);

    /// The lamps bound for a compute pass with a layout, at a set.
    public void BindCompute(CommandBuffer cmd, VkPipelineLayout layout, int set) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, layout, set, [Set], []);

    /// The colour of light at a colour temperature (kelvin), as bright as white is (its luminance 1).
    public static float3 ColourOf(float kelvin)
    {
        // (Tanner Helland's fit to the black body's colour, in 0-255 sRGB, made linear.)
        var t = kelvin / 100f;
        float r, g, b;
        if (t <= 66f)
        {
            r = 255f;
            g = 99.4708f * MathF.Log(t) - 161.1196f;
            b = t <= 19f ? 0f : 138.5177f * MathF.Log(t - 10f) - 305.0448f;
        }
        else
        {
            r = 329.6987f * MathF.Pow(t - 60f, -0.1332f);
            g = 288.1222f * MathF.Pow(t - 60f, -0.0755f);
            b = 255f;
        }

        static float Linear(float c) => MathF.Pow(Math.Clamp(c / 255f, 0f, 1f), 2.2f);
        var colour = new float3(Linear(r), Linear(g), Linear(b));
        var luminance = colour.X * 0.2126f + colour.Y * 0.7152f + colour.Z * 0.0722f;
        return colour * (1f / MathF.Max(luminance, 1e-4f));
    }

    public static void Shutdown()
    {
        if (_setLayout.IsNull())
            return;
        Gpu.Device.DestroyDescriptorSetLayout(_setLayout, Gpu.Device.VkAllocator);
        _setLayout = default;
    }

    public void Dispose()
    {
        var (uniforms, lights, bands, cells, pool, cull, layout) = (_uniforms, _lights, _bands, _cells, _pool, _cull, _computeLayout);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyPipeline(cull, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            uniforms.Dispose();
            lights.Dispose();
            bands.Dispose();
            cells.Dispose();
        });
    }
}
