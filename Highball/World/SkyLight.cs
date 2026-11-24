using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Settings;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The sun and the clear sky's light for a place and the settings' day and hour (SkyYear..SkyHour): the sun where it is then
/// (SunPosition), the sky's colours from light scattered through the air (Atmosphere), the light coming back up off the ground round
/// the camera, and the exposure the picture's fitted to the screen with. A uniform buffer (world.glsl's SkyUniforms) at set 0 of
/// every world pipeline, made again only when something in it changes.
public sealed unsafe class SkyLight : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4 SunDirection;
        public float4 SunColor;
        public float4 Zenith;
        public float4 Horizon;
        public float4 Ground;
        public float4 HorizonTowardsSun;
        public float4 GroundLit;
        public float4 Look;
    }

    /// v2's auto exposure aims the picture's measured brightness at this; a scene of the land in daylight measures about Measured.
    private const float MeasuredBrightness = 0.42f;
    private const float Measured = 0.4f;

    private readonly double _latitude, _longitude, _gridNorth;
    private VkDescriptorPool _pool;
    private BufferEx _buffer;
    private Uniforms _applied;
    private (int, int, int, float, float, float) _key = (-1, 0, 0, 0f, 0f, 0f);
    private float3 _groundColor = new(0.078f, 0.1f, 0.044f);

    public VkDescriptorSet Set { get; private set; }

    /// Unit vector towards the sun (x east, y up, z south).
    public float3 Sun => _applied.SunDirection.XYZ;

    public VkDescriptorSetLayout SetLayout { get; }

    /// At a place in degrees; gridNorth: how far true north is turned from the plane's north there (RouteProjection.GridNorth).
    public SkyLight(double latitude, double longitude, double gridNorth)
    {
        (_latitude, _longitude, _gridNorth) = (latitude, longitude, gridNorth);
        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
        };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        SetLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        Update(0f);
    }

    /// The colour of the land round the camera, for the light it sends back up (linear albedo).
    public void SetGround(float3 color) => _groundColor = color;

    /// Brings the buffer up to date with the settings. viewLimit: how far the land's seen (metres; 0 for no limit).
    public void Update(float viewLimit)
    {
        var s = Settings.Current;
        var exposure = s.Exposure * (s.AutoExposure ? MathF.Min(MathF.Max(MathF.Pow(MeasuredBrightness / Measured, 0.55f), 0.35f), 5f) : 1f);
        var ground = MathF.Round((_groundColor.X + _groundColor.Y * 3f + _groundColor.Z * 7f) * 200f);
        var key = (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, exposure, viewLimit + ground * 1e6f);
        if (key == _key)
            return;
        _key = key;

        var sun = SunPosition.At(_latitude, _longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour);
        var (sinElevation, cosElevation) = MathF.SinCos(sun.Elevation * MathF.PI / 180f);
        var (sinAzimuth, cosAzimuth) = MathF.SinCos((float)(sun.Azimuth + _gridNorth) * MathF.PI / 180f);
        var direction = new float3(sinAzimuth * cosElevation, sinElevation, -cosAzimuth * cosElevation);
        var colors = Atmosphere.Compute(direction);
        var upward = colors.Sun * MathF.Max(direction.Y, 0f) + colors.Zenith * 0.9f + colors.Horizon * 0.45f;
        var uniforms = new Uniforms
        {
            SunDirection = new float4(direction, 1f),
            SunColor = new float4(colors.Sun, 0f),
            Zenith = new float4(colors.Zenith, 0f),
            Horizon = new float4(colors.Horizon, 0f),
            Ground = new float4(colors.Ground, 0f),
            HorizonTowardsSun = new float4(colors.HorizonTowardsSun, 0f),
            GroundLit = new float4(_groundColor.X * upward.X, _groundColor.Y * upward.Y, _groundColor.Z * upward.Z, 0f),
            Look = new float4(exposure, viewLimit, 0f, 0f),
        };
        _applied = uniforms;
        Release();

        _buffer = Buffers.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)), VkBufferUsageFlags.UniformBufferBit, "sky.uniforms");
        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var info = new VkDescriptorBufferInfo { Buffer = _buffer.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        VkWriteDescriptorSet[] writes = [new() { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &info }];
        Gpu.Device.UpdateDescriptorSets(writes, []);
    }

    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) => cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 0, [Set], []);

    private void Release()
    {
        if (_pool.IsNull())
            return;
        var (pool, buffer) = (_pool, _buffer);
        _pool = default;
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            buffer.Dispose();
        });
    }

    public void Dispose()
    {
        Release();
        var layout = SetLayout;
        Gpu.Defer(() => Gpu.Device.DestroyDescriptorSetLayout(layout, Gpu.Device.VkAllocator));
    }
}
