using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.World;

/// One volume of cloud (as v2's), in metres over the route's ground. Tiles are the noise's size in metres (where clouds are, in x and z;
/// their shape; their detail), and must all divide Clouds.NoisePeriod (2,520 km) so nothing jumps when the camera's place in the noise
/// wraps.
public sealed record CloudShape(float Base, float Top, float Coverage, float Density, float TileX, float TileZ, float ShapeTile, float DetailTile)
{
    /// How much of where clouds are comes from honeycomb cells rather than smooth blobs, 0 to 1.
    public float Cells { get; init; }
    /// How slowly a cloud thickens from its edge to its middle: small makes cliffs, large makes domes.
    public float Ramp { get; init; } = 0.3f;
    /// How deep the billows bite, and how hard the edge they leave.
    public float Erosion { get; init; } = 0.85f;
    public float Sharpness { get; init; } = 0.35f;
    /// How much skylight reaches it: low for a thick layer with more cloud above.
    public float Ambient { get; init; } = 0.8f;
    /// How far the top leans over the bottom, in metres.
    public float Shear { get; init; } = 300f;
    /// Where a cloud's top falls away, as parts of the layer's height: at the edge of a cloud, and how much higher in its middle.
    public float TopStart { get; init; } = 0.05f;
    public float TopReach { get; init; } = 0.6f;
    /// How much of the sun gets into it: a sheet seen from under loses most of it on the way through.
    public float SunGain { get; init; } = 1f;
    /// How much of the layer's height its base fades in over: small is a flat base.
    public float BottomFade { get; init; } = 0.05f;
    /// How far a place's base can rise above the layer's bottom and its top fall below the layer's top, as parts of the layer's height.
    public float BaseWobble { get; init; } = 0.1f;
    public float TopWobble { get; init; } = 0.3f;
    /// How much the weather map's kind of cloud sets each place's top (0: only the top wobble does): flat where it's low, heaped, and
    /// reaching the layer's top where it's towering.
    public float Variety { get; init; }
    /// Where the lowest tops are, the flat clouds', as a part of the layer's height (with Variety).
    public float LowTop { get; init; } = 1f;
    /// How much where clouds are comes from the weather map's broad regions rather than its single clouds, 0 to 1: for storms tens of
    /// kilometres across.
    public float Broad { get; init; }
    /// How far broad noise pushes where clouds are about, as a part of the shape's tile, and how slowly that push changes with height
    /// (1 as fast as across; less, and a tall cloud leans smoothly rather than folding over itself).
    public float Push { get; init; } = 0.5f;
    public float PushRise { get; init; } = 1f;
    /// How far in from a cloud's edge its top keeps rising, as Ramp is (0: as far as Ramp): large makes towers that narrow to a dome
    /// rather than straight-sided columns.
    public float Dome { get; init; }
    /// How far broad 3D noise moves a cloud's edge in and out, 0 to 1: turrets up a tower's sides, where without it the edge runs
    /// straight up.
    public float Bulge { get; init; }
    /// How far the top spreads into an anvil, 0 to 1.
    public float Anvil { get; init; }

    /// How far each cloud's coverage swings as it forms, grows, shrinks and goes (0 none, 0.5 a lot: a share of the weather map's
    /// range), how long one lives (minutes), and how big the patches that do so together are (metres: noise moving through time, a size
    /// that divides Clouds.NoisePeriod). Growing, a cloud rises taller too.
    public float Life { get; init; }
    public float Lifetime { get; init; } = 60f;
    public float LifeSize { get; init; } = 12000f;
    /// How fast the billows inside it rise (metres a second): the shape's noise carried up through it.
    public float Rise { get; init; }
    /// How far its top rises and falls into turrets and the billows bump it (cauliflower tops), and how far they rag its base, as parts
    /// of a cloud's own height.
    public float Cauliflower { get; init; }
    public float BaseRag { get; init; }

    public static readonly CloudShape Cumulus = new(1100f, 4500f, 0.42f, 0.025f, 9000f, 9000f, 3000f, 700f)
    {
        Cells = 0.25f, Ramp = 0.3f, Ambient = 0.85f, Shear = 250f, TopStart = 0.04f, TopReach = 0.55f, BottomFade = 0.03f, BaseWobble = 0.03f, TopWobble = 0.25f,
        Variety = 0.85f, LowTop = 0.3f, Dome = 0.45f,
        Life = 0.3f, Lifetime = 25f, LifeSize = 12000f, Rise = 1.5f, Cauliflower = 0.2f, BaseRag = 0.015f,
    };

    public static readonly CloudShape Cumulonimbus = new(900f, 11000f, 0.28f, 0.03f, 60000f, 60000f, 4000f, 900f)
    {
        Cells = 0.1f, Ramp = 0.2f, Dome = 0.55f, Bulge = 0.35f, Push = 0.3f, PushRise = 0.6f, Ambient = 0.55f, Shear = 1200f, TopStart = 0.15f, TopReach = 0.85f, BottomFade = 0.015f, Anvil = 1f, BaseWobble = 0.02f, TopWobble = 0.15f,
        Variety = 0.6f, LowTop = 0.45f, Broad = 0.85f,
        Life = 0.18f, Lifetime = 70f, LifeSize = 60000f, Rise = 4f, Cauliflower = 0.05f, BaseRag = 0.01f,
    };

    public static readonly CloudShape Stratocumulus = new(650f, 1700f, 0.75f, 0.02f, 4000f, 6000f, 1600f, 500f)
    {
        Cells = 0.75f, Ramp = 0.25f, Ambient = 0.6f, Shear = 100f, TopStart = 0.45f, TopReach = 0.5f, BottomFade = 0.1f, BaseWobble = 0.15f, TopWobble = 0.35f,
        Dome = 0.3f, Life = 0.12f, Lifetime = 60f, LifeSize = 6000f, Rise = 0.3f, Cauliflower = 0.08f, BaseRag = 0.04f,
    };

    public static readonly CloudShape Stratus = new(200f, 850f, 1.15f, 0.006f, 12000f, 12000f, 6000f, 1500f)
    {
        SunGain = 0.3f, Ramp = 0.5f, Ambient = 0.5f, Erosion = 0.5f, Sharpness = 0.15f, Shear = 0f, TopStart = 0.6f, TopReach = 0.3f, BottomFade = 0.25f, BaseWobble = 0.3f, TopWobble = 0.4f,
        Life = 0.05f, Lifetime = 120f, LifeSize = 18000f, Cauliflower = 0.04f, BaseRag = 0.08f,
    };

    public static readonly CloudShape Nimbostratus = new(500f, 4300f, 1.2f, 0.012f, 20000f, 20000f, 5000f, 1200f)
    {
        SunGain = 0.5f, Ramp = 0.5f, Ambient = 0.42f, Erosion = 0.6f, Sharpness = 0.2f, Shear = 0f, TopStart = 0.6f, TopReach = 0.3f, BottomFade = 0.12f, BaseWobble = 0.2f, TopWobble = 0.45f,
        Life = 0.05f, Lifetime = 120f, LifeSize = 24000f, Cauliflower = 0.04f, BaseRag = 0.06f,
    };

    public static readonly CloudShape Altostratus = new(2900f, 4600f, 1.2f, 0.0016f, 21000f, 21000f, 8000f, 1800f)
    {
        SunGain = 0.35f, Ramp = 0.5f, Ambient = 0.6f, Erosion = 0.4f, Sharpness = 0.1f, Shear = 0f, TopStart = 0.6f, TopReach = 0.3f, BottomFade = 0.2f, BaseWobble = 0.25f, TopWobble = 0.4f,
        Life = 0.06f, Lifetime = 120f, LifeSize = 24000f, BaseRag = 0.05f,
    };

    public static readonly CloudShape Altocumulus = new(4900f, 5500f, 0.62f, 0.012f, 2400f, 3600f, 1000f, 300f)
    {
        Cells = 0.85f, Ramp = 0.2f, Ambient = 0.85f, Shear = 60f, TopStart = 0.3f, TopReach = 0.6f, BottomFade = 0.12f, BaseWobble = 0.2f, TopWobble = 0.35f,
        Life = 0.15f, Lifetime = 40f, LifeSize = 3000f, Rise = 0.2f, Cauliflower = 0.08f, BaseRag = 0.06f,
    };
}

/// The thin ice cloud over the volumes, if there's one: cirrus (strands and tufts), cirrostratus (a veil, with a halo round the sun), or
/// cirrocumulus (tiny flakes in rows).
public enum HighCloud
{
    None = -1,
    Cirrus = 0,
    Cirrostratus = 1,
    Cirrocumulus = 2,
}

/// One of the skies the Clouds setting offers (v2's cloud types, the ones worth having): up to two volumes, a thin ice cloud over them,
/// and how far it greys the sky (Overcast, 0 to 1: the light, the shade and the haze; the sun's glare and rays dimmed with it).
public sealed record CloudPreset(string Id, string Label, CloudShape? Lower = null, CloudShape? Upper = null, HighCloud High = HighCloud.None)
{
    public float HighHeight { get; init; } = 9000f;
    public float HighOpacity { get; init; } = 0.6f;
    public float Overcast { get; init; }

    /// Ten skies: clear; fair weather (cumulus of every size, patches of altocumulus, cirrus over them); layered (stratocumulus under
    /// altostratus); storm (cumulonimbus under a cirrostratus veil); and the types alone: cumulus, stratocumulus, altocumulus,
    /// nimbostratus (overcast), cumulonimbus (towers to 11 km, 36,000 ft) and cirrus. Where each is, and how big, the weather map says.
    public static readonly CloudPreset[] All =
    [
        new("Clear", "Clear"),
        new("FairWeather", "Fair weather", CloudShape.Cumulus, CloudShape.Altocumulus with { Coverage = 0.25f }, HighCloud.Cirrus) { HighOpacity = 0.45f },
        new("Layered", "Layered", CloudShape.Stratocumulus, CloudShape.Altostratus) { Overcast = 0.7f },
        new("Storm", "Storm", CloudShape.Cumulonimbus, High: HighCloud.Cirrostratus) { Overcast = 0.25f, HighOpacity = 0.3f },
        new("Cumulus", "Cumulus", CloudShape.Cumulus),
        new("Stratocumulus", "Stratocumulus", CloudShape.Stratocumulus) { Overcast = 0.45f },
        new("Altocumulus", "Altocumulus", CloudShape.Altocumulus) { Overcast = 0.15f },
        new("Nimbostratus", "Overcast", CloudShape.Nimbostratus) { Overcast = 1f },
        new("Cumulonimbus", "Cumulonimbus", CloudShape.Cumulonimbus) { Overcast = 0.2f },
        new("Cirrus", "Cirrus", High: HighCloud.Cirrus) { HighOpacity = 0.5f },
    ];

    /// By id, or fair weather for one that isn't known.
    public static CloudPreset Find(string id) => Array.Find(All, p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[1];

    /// How far a sky turning from one preset to another greys the light (0 to 1).
    public static float OvercastOf(string from, string to, float blend)
    {
        var (a, b) = (Find(from).Overcast, Find(to).Overcast);
        return a + (b - a) * Math.Clamp(blend, 0f, 1f);
    }
}

/// Volumetric clouds over the procedural sky, as v2's were shaped and lit (clouds_common.glsl). Before the world's drawn, their shadow on
/// the ground round the camera is mapped (clouds_shadow.comp; shadows.glsl reads it). After it, they're marched at a share of the
/// screen's size, one pixel in each n x n block a frame (clouds_march.comp), settled with last frame's where the rest came from
/// (clouds_resolve.comp), and laid over the world where they start nearer than its surface (cloud_composite.frag). Their noise is made
/// once, on the GPU, with its mips (clouds_noise.comp).
///
/// How fine, by the Cloud quality setting: Low, a quarter the screen's size a side, one pixel in 16 a frame, at most 32 steps through a
/// layer and 3 toward the sun, out to 70 km; Medium, a quarter, one in 4, 40 and 4, 100 km; High, a half, one in 4, 48 and 5, 140 km;
/// Ultra, a half, every pixel, 64 and 6, 140 km. What's marched depends only on the screen, never on the route's size.
public sealed unsafe class Clouds : IDisposable
{
    /// The quality levels: share of the screen a side, the march's grid, the most steps through a layer and toward the sun, how far.
    private static readonly (int Scale, int Grid, int Steps, int LightSteps, float Reach)[] Levels =
    [
        (4, 4, 32, 3, 70000f), (4, 2, 40, 4, 100000f), (2, 2, 48, 5, 140000f), (2, 1, 64, 6, 140000f),
    ];

    /// The camera's place in the noise wraps at this, a whole number of every tile, so nothing jumps when it does.
    private const double NoisePeriod = 2520000.0;

    /// The noise's side (texels), and the shadow map's side and half its width (metres).
    private const int NoiseSize = 128, ShadowSide = 256;
    private const float ShadowHalfWidth = 20000f;

    /// The weather map's side (squares) and a square's side (metres, dividing NoisePeriod), and NoisePeriod in squares.
    private const int WeatherSide = 2048, WeatherPeriod = 18000;
    private const double WeatherSquare = NoisePeriod / WeatherPeriod;

    /// The wind the clouds drift on (metres a second, east; a third as much south).
    private const double Wind = 7.0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Layer
    {
        public float4 Heights, Tiles, Profile, Look, Look2, Relief, Flow, Life, Life2;
    }

    /// The most volumes marched at once: two skies' two each, while one turns into the other.
    private const int MostVolumes = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4x4 PreviousViewProjection;
        public float4 Right, Up, Forward, Sun, SunColor, Zenith, Horizon, Offset, Frame, Ground, Motion, High, Quality, LowSize;
        public Layer Layer0, Layer1, Layer2, Layer3;
        public float4 Weather;
        public float4 High2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositePush
    {
        public float4 Right, Up, Forward, Camera, Sun;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _setLayout, _noiseSetLayout, _compositeSetLayout;
    private readonly VkPipelineLayout _layout, _noiseLayout, _compositeLayout, _weatherLayout;
    private readonly VkPipeline _march, _resolve, _shadow, _weatherFill;
    private readonly VkPipeline _composite;
    private readonly BufferEx _uniforms;
    private readonly StorageImage _noise;

    /// What the sky's doing round the camera (clouds_weather.comp), and the first square it holds (the world's grid of squares, x and
    /// z), none before it's first made.
    private readonly StorageImage _weather;
    private readonly VkDescriptorPool _weatherPool;
    private readonly VkDescriptorSet _weatherSet;
    private (long X, long Z)? _weatherAt;

    /// The clouds' shadow on the ground (r: how much light gets through), and where it lies: xy its middle relative to the camera, z
    /// one over its width, w 1 (shadows.glsl's clouds).
    public StorageImage ShadowMap { get; }

    /// The noise the clouds are carved from (red billows; green the same, finer; blue smooth), which the exhaust's carved from too.
    public StorageImage Noise => _noise;
    public float4 ShadowArea { get; private set; }

    /// The picture's: what was marched this frame, and the settled history (two, last frame's read and this frame's written).
    private StorageImage? _freshColor, _freshDistance;
    private readonly StorageImage?[] _historyColor = new StorageImage?[2], _historyDistance = new StorageImage?[2];
    private VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[2], _compositeSets = new VkDescriptorSet[2];
    private (int2 Size, int Level, int Version) _built = (default, -1, -1);
    private int _current;
    private long _frame;

    /// The volumes drawn this frame (a sky's, or two skies' while one turns into the other: each with how much of it there is, 0 to 1,
    /// and its coverage), the ice sheets (kind, opacity and how far it's thinned), and how far the sky greys the light.
    private readonly (CloudShape Shape, float Amount, float Coverage)[] _volumes = new (CloudShape, float, float)[MostVolumes];
    private int _volumeCount;
    private readonly (HighCloud Kind, float Opacity, float Thin, float Height)[] _highs = new (HighCloud, float, float, float)[2];
    private int _highCount;
    private float _overcast;

    /// How long the clouds have lived (seconds, the game's real time): their forming and thinning, and their billows' rise.
    private double _age;
    private (double X, double Z) _drift, _step;
    private double? _ground;
    private double _groundTarget;
    private (double X, double Z)? _groundMeasured;
    private float4x4 _previousViewProjection;

    /// Sent somewhere else, its ground's taken as it's first measured there (the ground there maybe not in yet), not eased to.
    private bool _snapGround;
    private (double X, double Y, double Z) _previousCamera;
    private Uniforms _values;

    /// Whether there are clouds to march and lay over the world this frame.
    public bool Active => _volumeCount > 0 || _highCount > 0;

    /// How much of the sun's glare and rays get through the sky's cloud (1 clear).
    public float SunVeil => 1f - _overcast * 0.85f;

    public Clouds()
    {
        VkDescriptorSetLayoutBinding Binding(int binding, VkDescriptorType type, VkShaderStageFlags stages) =>
            new() { Binding = binding, DescriptorType = type, DescriptorCount = 1, StageFlags = stages };
        const VkDescriptorType sampled = VkDescriptorType.CombinedImageSampler, storage = VkDescriptorType.StorageImage;
        const VkShaderStageFlags compute = VkShaderStageFlags.ComputeBit;

        // (0 the uniforms; 1 the noise; 2 the weather map; 3 the world's depth; 4, 5 what's marched; 6, 7 last frame's settled; 8, 9
        // this frame's; 10 the shadow map.)
        var bindings = stackalloc VkDescriptorSetLayoutBinding[11];
        bindings[0] = Binding(0, VkDescriptorType.UniformBuffer, compute);
        bindings[1] = Binding(1, sampled, compute);
        bindings[2] = Binding(3, sampled, compute);
        bindings[3] = Binding(4, storage, compute);
        bindings[4] = Binding(5, storage, compute);
        bindings[5] = Binding(6, sampled, compute);
        bindings[6] = Binding(7, sampled, compute);
        bindings[7] = Binding(8, storage, compute);
        bindings[8] = Binding(9, storage, compute);
        bindings[9] = Binding(10, storage, compute);
        bindings[10] = Binding(2, sampled, compute);
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 11, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);

        var noiseBinding = Binding(0, storage, compute);
        var noiseInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &noiseBinding };
        _noiseSetLayout = Gpu.Device.CreateDescriptorSetLayout(in noiseInfo, Gpu.Device.VkAllocator);

        var compositeBindings = stackalloc VkDescriptorSetLayoutBinding[3];
        for (var i = 0; i < 3; i++)
            compositeBindings[i] = Binding(i, sampled, VkShaderStageFlags.FragmentBit);
        var compositeInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 3, Bindings = compositeBindings };
        _compositeSetLayout = Gpu.Device.CreateDescriptorSetLayout(in compositeInfo, Gpu.Device.VkAllocator);

        _layout = Pipelines.Layout(0, _setLayout);
        _noiseLayout = Pipelines.Layout(0, _noiseSetLayout);
        _weatherLayout = Pipelines.ComputeLayout(sizeof(float4), _noiseSetLayout);
        _compositeLayout = Pipelines.Layout(Marshal.SizeOf<CompositePush>(), _compositeSetLayout, Sky.SetLayout, SunShadows.SetLayout);

        using var march = Shader.Load("clouds_march.comp");
        using var resolve = Shader.Load("clouds_resolve.comp");
        using var shadow = Shader.Load("clouds_shadow.comp");
        _march = Pipelines.CreateCompute(march, _layout);
        _resolve = Pipelines.CreateCompute(resolve, _layout);
        _shadow = Pipelines.CreateCompute(shadow, _layout);
        using var weather = Shader.Load("clouds_weather.comp");
        _weatherFill = Pipelines.CreateCompute(weather, _weatherLayout);
        using var fullscreen = Shader.Load("fullscreen.vert");
        using var frag = Shader.Load("cloud_composite.frag");
        _composite = Pipelines.Create(new PipelineDesc
        {
            Vertex = fullscreen, Fragment = frag, Layout = _compositeLayout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });

        _uniforms = Buffers.Create(sizeof(Uniforms), VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "clouds.uniforms");
        _noise = new StorageImage(NoiseSize, NoiseSize, NoiseSize, VkFormat.R8G8B8A8UNorm, true, true, "clouds.noise");
        ShadowMap = new StorageImage(ShadowSide, ShadowSide, 1, VkFormat.R16SFloat, false, false, "clouds.shadow");
        _weather = new StorageImage(WeatherSide, WeatherSide, 1, VkFormat.R8G8B8A8UNorm, false, true, "clouds.weather");
        MakeNoise();

        var weatherSize = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 };
        var weatherPoolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &weatherSize };
        _weatherPool = Gpu.Device.CreateDescriptorPool(in weatherPoolInfo, Gpu.Device.VkAllocator);
        var weatherSetLayout = _noiseSetLayout;
        var weatherAllocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _weatherPool, DescriptorSetCount = 1, SetLayouts = &weatherSetLayout };
        var weatherSets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in weatherAllocate, weatherSets);
        _weatherSet = weatherSets[0];
        var weatherWritten = new VkDescriptorImageInfo { ImageView = _weather.View, ImageLayout = VkImageLayout.General };
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = _weatherSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &weatherWritten }], []);
    }

    /// The weather map brought round the camera's place in the noise (its x and z, metres): the squares that have come into it made, a
    /// strip at a time, or all of it when it's moved further than its side (the first time, or when the camera's place wraps).
    private void FollowWeather(CommandBuffer cmd, double x, double z)
    {
        var at = ((long)Math.Floor(x / WeatherSquare) - WeatherSide / 2, (long)Math.Floor(z / WeatherSquare) - WeatherSide / 2);
        if (_weatherAt == at)
            return;

        var strips = new List<(long X, long Z, long W, long H)>(2);
        if (_weatherAt is not { } was || Math.Abs(at.Item1 - was.X) >= WeatherSide || Math.Abs(at.Item2 - was.Z) >= WeatherSide)
            strips.Add((at.Item1, at.Item2, WeatherSide, WeatherSide));
        else
        {
            var dx = at.Item1 - was.X;
            var dz = at.Item2 - was.Z;
            if (dx > 0)
                strips.Add((was.X + WeatherSide, at.Item2, dx, WeatherSide));
            else if (dx < 0)
                strips.Add((at.Item1, at.Item2, -dx, WeatherSide));
            if (dz > 0)
                strips.Add((at.Item1, was.Z + WeatherSide, WeatherSide, dz));
            else if (dz < 0)
                strips.Add((at.Item1, at.Item2, WeatherSide, -dz));
        }
        _weatherAt = at;

        // (Whatever read the squares being made, last frame, done first.)
        var read = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [read], [], []);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _weatherFill);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _weatherLayout, 0, [_weatherSet], []);
        foreach (var (sx, sz, w, h) in strips)
        {
            cmd.PushConstants(_weatherLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, new float4(sx, sz, w, h));
            cmd.Dispatch((int)((w + 7) / 8), (int)((h + 7) / 8), 1);
        }
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// The noise made, and its mips, once (and the shadow map cleared to full light).
    private void MakeNoise()
    {
        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        var pool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        using var shader = Shader.Load("clouds_noise.comp");
        var pipeline = Pipelines.CreateCompute(shader, _noiseLayout);
        var layout = _noiseSetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        var written = new VkDescriptorImageInfo { ImageView = _noise.View, ImageLayout = VkImageLayout.General };
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = sets[0], DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &written }], []);

        Gpu.Submit(cmd =>
        {
            cmd.BindPipeline(VkPipelineBindPoint.Compute, pipeline);
            cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _noiseLayout, 0, [sets[0]], []);
            cmd.Dispatch(NoiseSize / 8, NoiseSize / 8, NoiseSize / 8);
            _noise.GenerateMips(cmd);

            var clear = new VkClearColorValue();
            clear.Float32 = new float4(1f, 1f, 1f, 1f);
            var range = Subresources.Full(VkImageAspectFlags.ColorBit);
            cmd.ClearColorImage(ShadowMap.VkImage, VkImageLayout.General, &clear, [range]);
            var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [done], [], []);
        });
        Pipelines.Destroy(pipeline, default);
        Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
    }

    /// The picture's images and their sets, for a target this size at this quality (and its depth's view).
    private void Build(RenderTarget target, int level)
    {
        if (_built == (target.Size, level, target.Version))
            return;
        Release();
        _built = (target.Size, level, target.Version);
        var scale = Levels[level].Scale;
        var (w, h) = (Math.Max(1, (target.Size.X + scale - 1) / scale), Math.Max(1, (target.Size.Y + scale - 1) / scale));
        _freshColor = new StorageImage(w, h, 1, VkFormat.R16G16B16A16SFloat, false, false, "clouds.fresh");
        _freshDistance = new StorageImage(w, h, 1, VkFormat.R32SFloat, false, false, "clouds.fresh.distance");
        for (var k = 0; k < 2; k++)
        {
            _historyColor[k] = new StorageImage(w, h, 1, VkFormat.R16G16B16A16SFloat, false, false, $"clouds.history{k}");
            _historyDistance[k] = new StorageImage(w, h, 1, VkFormat.R32SFloat, false, false, $"clouds.history{k}.distance");
        }

        var poolSizes = stackalloc VkDescriptorPoolSize[3];
        poolSizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 2 };
        poolSizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 16 };
        poolSizes[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 10 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 4, PoolSizeCount = 3, PoolSizes = poolSizes };
        _pool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);

        VkDescriptorSet Allocate(VkDescriptorSetLayout layout)
        {
            var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
            var sets = new VkDescriptorSet[1];
            Gpu.Device.AllocateDescriptorSets(in allocate, sets);
            return sets[0];
        }

        static VkDescriptorImageInfo Read(StorageImage image) => new() { Sampler = image.Sampler, ImageView = image.View, ImageLayout = VkImageLayout.General };
        static VkDescriptorImageInfo Write(StorageImage image) => new() { ImageView = image.View, ImageLayout = VkImageLayout.General };
        var depth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = target.DepthView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal };
        var buffer = new VkDescriptorBufferInfo { Buffer = _uniforms.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        const VkDescriptorType sampled = VkDescriptorType.CombinedImageSampler, storage = VkDescriptorType.StorageImage;
        for (var k = 0; k < 2; k++)
        {
            // (Set k reads history k, last frame's, and writes the other.)
            var set = _sets[k] = Allocate(_setLayout);
            var images = stackalloc VkDescriptorImageInfo[10];
            images[0] = Read(_noise);
            images[1] = depth;
            images[2] = Write(_freshColor);
            images[3] = Write(_freshDistance);
            images[4] = Read(_historyColor[k]!);
            images[5] = Read(_historyDistance[k]!);
            images[6] = Write(_historyColor[1 - k]!);
            images[7] = Write(_historyDistance[1 - k]!);
            images[8] = Write(ShadowMap);
            images[9] = Read(_weather);
            int[] at = [1, 3, 4, 5, 6, 7, 8, 9, 10, 2];
            VkDescriptorType[] types = [sampled, sampled, storage, storage, sampled, sampled, storage, storage, storage, sampled];
            var writes = new VkWriteDescriptorSet[11];
            writes[0] = new VkWriteDescriptorSet { DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &buffer };
            for (var b = 0; b < 10; b++)
                writes[b + 1] = new VkWriteDescriptorSet { DstSet = set, DstBinding = at[b], DescriptorCount = 1, DescriptorType = types[b], ImageInfo = images + b };
            Gpu.Device.UpdateDescriptorSets(writes, []);

            // (Composite set k reads what set k wrote: history 1 - k.)
            var composite = _compositeSets[k] = Allocate(_compositeSetLayout);
            var reads = stackalloc VkDescriptorImageInfo[3];
            reads[0] = Read(_historyColor[1 - k]!);
            reads[1] = Read(_historyDistance[1 - k]!);
            reads[2] = depth;
            var compositeWrites = new VkWriteDescriptorSet[3];
            for (var b = 0; b < 3; b++)
                compositeWrites[b] = new VkWriteDescriptorSet { DstSet = composite, DstBinding = b, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = reads + b };
            Gpu.Device.UpdateDescriptorSets(compositeWrites, []);
        }

        _frame = 0;
    }

    /// A volume as the shaders read it, its heights the world's (over the ground the clouds are over): so much of it (amount, 0 to 1:
    /// its coverage and density scaled by it as it forms or thins away), its coverage that, and its life as old as age (seconds).
    private Layer Describe(int k, float ground, double age)
    {
        if (k >= _volumeCount)
            return default;
        var (shape, amount, coverage) = _volumes[k];
        // (Its life's place in time: the noise passed through a quarter of its tile (one cell) a lifetime. Its billows' rise wrapped
        // at a whole number of both its noises' tiles, so they never jump.)
        var phase = age / (shape.Lifetime * 60.0 * 4.0);
        phase -= Math.Floor(phase);
        var wrap = (double)Lcm((long)shape.ShapeTile, (long)shape.DetailTile);
        var rise = age * shape.Rise;
        rise -= Math.Floor(rise / wrap) * wrap;
        return new Layer
        {
            Heights = new float4(ground + shape.Base, ground + shape.Top, coverage * amount, shape.Density * (0.4f + 0.6f * amount)),
            Tiles = new float4(shape.TileX, shape.TileZ, shape.ShapeTile, shape.DetailTile),
            Profile = new float4(shape.BottomFade, shape.TopStart, shape.TopReach, shape.Anvil),
            Look = new float4(shape.Cells, shape.Ramp, shape.Erosion, shape.Sharpness),
            Look2 = new float4(shape.Ambient, shape.Broad, shape.Shear, shape.SunGain),
            Relief = new float4(shape.BaseWobble, shape.TopWobble, shape.Variety, shape.LowTop),
            Flow = new float4(shape.Push, shape.PushRise, shape.Dome, shape.Bulge),
            Life = new float4(amount, (float)phase, shape.Life, (float)rise),
            Life2 = new float4(shape.LifeSize, shape.Cauliflower, shape.BaseRag, 0f),
        };
    }

    private static long Lcm(long a, long b)
    {
        static long Gcd(long a, long b) => b == 0 ? a : Gcd(b, a % b);
        return a <= 0 || b <= 0 ? Math.Max(Math.Max(a, b), 1) : a / Gcd(a, b) * b;
    }

    /// The volumes and ice sheets of a sky turning from one preset into another, so far (blend, 0 to 1): the first's thinning away as
    /// the second's forms; a volume in both (the same but for its coverage) kept whole, its coverage between theirs.
    private void Take(CloudPreset from, CloudPreset to, float blend)
    {
        _volumeCount = 0;
        _highCount = 0;
        blend = Math.Clamp(blend, 0f, 1f);
        static bool Same(CloudShape a, CloudShape b) => a == b || a with { Coverage = 0f } == b with { Coverage = 0f };

        CloudShape? Going(int i) => i == 0 ? from.Lower : from.Upper;
        CloudShape? Coming(int i) => i == 0 ? to.Lower : to.Upper;
        Span<bool> kept = stackalloc bool[2];
        for (var i = 0; i < 2; i++)
        {
            if (Going(i) is not { } g)
                continue;
            var match = -1;
            for (var c = 0; c < 2; c++)
                if (!kept[c] && Coming(c) is { } other && Same(g, other))
                    match = c;
            if (match >= 0)
            {
                kept[match] = true;
                _volumes[_volumeCount++] = (g, 1f, g.Coverage + (Coming(match)!.Coverage - g.Coverage) * blend);
            }
            else if (1f - blend > 0.002f)
                _volumes[_volumeCount++] = (g, 1f - blend, g.Coverage);
        }
        for (var c = 0; c < 2; c++)
            if (!kept[c] && Coming(c) is { } shape && blend > 0.002f)
                _volumes[_volumeCount++] = (shape, blend, shape.Coverage);

        // (The ice: one kind in both, its opacity between theirs; else the one going thinned away as the other's thinned in.)
        void High(HighCloud kind, float opacity, float amount, float height)
        {
            if (kind != HighCloud.None && amount > 0.002f)
                _highs[_highCount++] = (kind, opacity * Math.Min(amount * 3f, 1f), (1f - amount) * 0.35f, height);
        }
        if (from.High == to.High)
            High(from.High, from.HighOpacity + (to.HighOpacity - from.HighOpacity) * blend, 1f, from.HighHeight + (to.HighHeight - from.HighHeight) * blend);
        else
        {
            High(from.High, from.HighOpacity, 1f - blend, from.HighHeight);
            High(to.High, to.HighOpacity, blend, to.HighHeight);
        }
        _overcast = from.Overcast + (to.Overcast - from.Overcast) * blend;
    }

    /// The clouds' uniforms brought up to date and their shadow on the ground mapped. Before the world's drawn (outside any pass).
    public void Prepare(CommandBuffer cmd, Camera camera, float aspect, TerrainSource source, Sky sky)
    {
        var s = RailWerkz.Core.Settings.Settings.Current;
        var weatherNow = Highball.Sim.Weather.Now;
        if (sky.Name == Sky.Procedural)
            Take(CloudPreset.Find(weatherNow.CloudsFrom), CloudPreset.Find(weatherNow.Clouds), weatherNow.CloudsBlend);
        else
            Take(CloudPreset.All[0], CloudPreset.All[0], 1f);
        _age += Time.RealDelta;
        var level = Levels[Math.Clamp(s.CloudQuality, 0, Levels.Length - 1)];

        // (The ground they're over: the region's, as a cloud base is, not the ground under the camera, or every cloud in the sky rises
        // and sinks as the camera crosses a ridge or a valley. The middle height of the ground over 30 km round the camera, measured
        // again only when it's moved 2 km, and eased to over a minute or so. Sent somewhere else (Camera.Jumped), measured there at once
        // and taken as it is, and the clouds' history, last frame's picture of the sky somewhere else, not used.)
        var jumped = _frame > 0 && Camera.Jumped(_previousCamera, camera);
        if (jumped)
            (_groundMeasured, _snapGround) = (null, true);
        if (_groundMeasured is not { } measured || Math.Abs(camera.X - measured.X) > 2000.0 || Math.Abs(camera.Z - measured.Z) > 2000.0)
            MeasureGround(source, camera.X, camera.Z);
        if (_groundMeasured is not null)
        {
            _ground = _ground is { } was && !_snapGround ? was + (_groundTarget - was) * Math.Min(Time.RealDelta / 40.0, 1.0) : _groundTarget;
            _snapGround = false;
        }
        var ground = _ground is { } settled ? (float)settled : source.HeightAt(camera.X, camera.Z);

        // (The weather's wind pushes the noise, stronger aloft (twice the ground's, never less than a light drift east), so the clouds
        // move the same whichever way the camera goes.)
        var (windX, windZ) = Highball.Sim.Weather.Now.Wind;
        var aloft = Math.Sqrt(windX * windX + windZ * windZ);
        var (driftX, driftZ) = aloft < 0.1 ? (Wind, Wind * 0.35) : (windX / aloft * Math.Max(aloft * 2.0, Wind), windZ / aloft * Math.Max(aloft * 2.0, Wind));
        _step = (driftX * Time.RealDelta, driftZ * Time.RealDelta);
        _drift = (_drift.X + _step.X, _drift.Z + _step.Z);
        static double Wrap(double value) => value - Math.Floor(value / NoisePeriod) * NoisePeriod;
        var (noiseX, noiseZ) = (Wrap(camera.X - _drift.X), Wrap(camera.Z - _drift.Z));
        FollowWeather(cmd, noiseX, noiseZ);

        // (The shadow map's middle on its grid as the camera moves, or its texels crawl over the ground.)
        var texel = ShadowHalfWidth * 2.0 / ShadowSide;
        var (mapX, mapZ) = (Math.Round(camera.X / texel) * texel, Math.Round(camera.Z / texel) * texel);
        var middle = new float2((float)(mapX - camera.X), (float)(mapZ - camera.Z));
        ShadowArea = new float4(middle.X, middle.Y, 1f / (ShadowHalfWidth * 2f), 1f);

        var volumes = _volumeCount;
        float4 HighOf(int k) => k < _highCount
            ? new float4(ground + _highs[k].Height, _highs[k].Opacity, (float)_highs[k].Kind, _highs[k].Thin)
            : new float4(1e30f, 0f, -1f, 0f);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var low = _freshColor is { } fresh ? new float2(fresh.Width, fresh.Height) : new float2(1f);
        _values = new Uniforms
        {
            PreviousViewProjection = _previousViewProjection,
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, camera.Near),
            Sun = new float4(sky.SunDirection, 0f),
            SunColor = new float4(sky.SunColor, 0f),
            Zenith = new float4(sky.Zenith, 0f),
            Horizon = new float4(sky.Horizon, 0f),
            Offset = new float4((float)noiseX, (float)camera.Y, (float)noiseZ, (float)camera.Y),
            Frame = new float4(_frame % 1024, level.Grid, _frame > 0 && !jumped ? 1f : 0f, ShadowHalfWidth),
            Ground = new float4(ground - (float)camera.Y, volumes, middle.X, middle.Y),
            Motion = new float4((float)(camera.X - _previousCamera.X - _step.X), (float)(camera.Y - _previousCamera.Y), (float)(camera.Z - _previousCamera.Z - _step.Z), 0f),
            High = HighOf(0),
            High2 = HighOf(1),
            Quality = new float4(level.Steps, level.LightSteps, level.Reach, 0f),
            LowSize = new float4(low.X, low.Y, 0f, 0f),
            Layer0 = Describe(0, ground, _age),
            Layer1 = Describe(1, ground, _age),
            Layer2 = Describe(2, ground, _age),
            Layer3 = Describe(3, ground, _age),
            Weather = new float4((float)(1.0 / (WeatherSide * WeatherSquare)), 0f, 0f, 0f),
        };
        Upload(cmd);

        // (The shadow map, now, for the world's drawn with it.)
        if (_sets[0].IsNull())
            return;
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _shadow);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _layout, 0, [_sets[_current]], []);
        cmd.Dispatch((ShadowSide + 7) / 8, (ShadowSide + 7) / 8, 1);
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// The middle (median) height of the ground on a 7 x 7 grid over 30 km round a point, leaving out places off the route's tiles
    /// (read as 0); none taken while nothing round it is known yet.
    private void MeasureGround(TerrainSource source, double x, double z)
    {
        Span<float> heights = stackalloc float[49];
        var count = 0;
        for (var i = -3; i <= 3; i++)
            for (var k = -3; k <= 3; k++)
            {
                var height = source.HeightAt(x + i * 5000.0, z + k * 5000.0);
                if (height != 0f)
                    heights[count++] = height;
            }

        if (count == 0)
        {
            _groundMeasured = null;
            return;
        }
        heights[..count].Sort();
        _groundTarget = heights[count / 2];
        _groundMeasured = (x, z);
    }

    private void Upload(CommandBuffer cmd)
    {
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.UniformReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);
        cmd.UpdateBuffer(_uniforms.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in _values)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// The clouds marched and settled, after the world's drawn and its depth's readable (outside any pass).
    public void March(CommandBuffer cmd, Camera camera, float aspect, RenderTarget target)
    {
        var s = RailWerkz.Core.Settings.Settings.Current;
        var levelIndex = Math.Clamp(s.CloudQuality, 0, Levels.Length - 1);
        var level = Levels[levelIndex];
        var rebuilt = _built != (target.Size, levelIndex, target.Version);
        Build(target, levelIndex);
        if (rebuilt)
        {
            // (Its size known now: the uniforms again, with it, and no last frame to take from.)
            _values.LowSize = new float4(_freshColor!.Width, _freshColor.Height, 0f, 0f);
            _values.Frame = new float4(0f, level.Grid, 0f, ShadowHalfWidth);
            Upload(cmd);
        }

        _previousViewProjection = camera.ViewProjection(aspect);
        _previousCamera = (camera.X, camera.Y, camera.Z);
        if (!Active)
            return;

        var (w, h) = (_freshColor!.Width, _freshColor.Height);
        var between = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _march);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _layout, 0, [_sets[_current]], []);
        var blocks = ((w + level.Grid - 1) / level.Grid, (h + level.Grid - 1) / level.Grid);
        cmd.Dispatch((blocks.Item1 + 7) / 8, (blocks.Item2 + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [between], [], []);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _resolve);
        cmd.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None,
            [between], [], []);
        _frame++;
    }

    /// The clouds laid over the world, inside a pass drawing over its resolved picture (RenderTarget.BeginBlend); shadows' set for the
    /// light in the air in front of them.
    public void Composite(CommandBuffer cmd, Camera camera, float aspect, Sky sky, SunShadows shadows)
    {
        if (!Active || _compositeSets[0].IsNull())
            return;
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var push = new CompositePush
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, camera.Near),
            Camera = new float4((float)camera.X, (float)camera.Y, (float)camera.Z, 0f),
            Sun = new float4(sky.SunDirection, 0f),
        };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _composite);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _compositeLayout, 0, [_compositeSets[_current]], []);
        sky.Bind(cmd, _compositeLayout);
        shadows.Bind(cmd, _compositeLayout);
        cmd.PushConstants(_compositeLayout, Stages, ByteSize.Zero, push);
        cmd.Draw(3, 1, 0, 0);
        // (Next frame reads what this one wrote.)
        _current = 1 - _current;
    }

    private void Release()
    {
        _freshColor?.Dispose();
        _freshDistance?.Dispose();
        for (var k = 0; k < 2; k++)
        {
            _historyColor[k]?.Dispose();
            _historyDistance[k]?.Dispose();
        }

        if (!_pool.IsNull())
        {
            var pool = _pool;
            _pool = default;
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        }

        _sets[0] = _sets[1] = _compositeSets[0] = _compositeSets[1] = default;
    }

    public void Dispose()
    {
        Release();
        _noise.Dispose();
        _weather.Dispose();
        ShadowMap.Dispose();
        var uniforms = _uniforms;
        Gpu.Defer(uniforms.Dispose);
        Pipelines.Destroy(_march, default);
        Pipelines.Destroy(_resolve, default);
        Pipelines.Destroy(_shadow, _layout);
        Pipelines.Destroy(_weatherFill, _weatherLayout);
        Pipelines.Destroy(_composite, _compositeLayout);
        Pipelines.Destroy(default, _noiseLayout);
        var (set, noiseSet, compositeSet, weatherPool) = (_setLayout, _noiseSetLayout, _compositeSetLayout, _weatherPool);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyDescriptorPool(weatherPool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(set, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(noiseSet, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(compositeSet, Gpu.Device.VkAllocator);
        });
    }
}
