using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The waves on lakes and rivers as an FFT ocean (water_waves.glsl), KSA's ported: three cascades of tiles, each Size texels a side and
/// its own size across the world, each frame evolved to now and turned by inverse FFTs into the slopes and shading data water.frag
/// reads (Slopes, Shading: mipmapped, so its roughness holds at any distance). Its spectrum's made again only when the wind changes.
/// The same whatever the map: a few small FFTs a frame, run only while there's water drawn.
public sealed unsafe class WaterWaves : IDisposable
{
    public const int Cascades = 3;

    /// Each cascade's size (metres): the smallest, each next this many times it. Lake waves are short (fetch-limited: a metre or two
    /// in a breeze, five or six in a gale), so the cascades run from ripples to the longest a big lake gets.
    public static readonly float[] Sizes = [2.5f, 17.5f, 122.5f];

    /// How far the wind's taken to have blown over the water (metres: an ordinary lake's), how deep it's taken to be (metres), and how
    /// closely the waves follow the wind's way (0 every way alike, 1 the spectrum's own spreading).
    private const float Fetch = 2000f, Depth = 10f, Directionality = 0.8f, Gravity = 9.81f;

    /// The least wind the spectrum's made for (metres a second: it has no waves at none), and how far the wind changes before it's made
    /// again (metres a second, radians).
    private const float LeastWind = 0.5f, WindChanges = 0.2f, TurnChanges = 0.03f;

    /// The winds the waves grow in (metres a second): glass in still air, ripples coming up in a light air, the spectrum's waves in full
    /// by a gentle breeze. (The spectrum alone leaves centimetre waves as steep at any wind: only their reach grows with it.)
    private const float CalmBelow = 0.2f, FullFrom = 5f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public int Vertical, Size;
        public float WindSpeed, WindDirection;
        public float4 Time;
        public float Directionality, Fetch, Depth, Gravity;
        public float4 Cascades;
    }

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _spectrum, _evolve, _fft, _finish;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private StorageImage[] _spectra = [], _displacements = [], _derivatives = [], _slopes = [], _shading = [];
    private bool _spectrumDue = true;
    private float _windSpeed = -1f, _windDirection, _wind = -1f;

    /// Texels a side (0: not made yet).
    public int Size { get; private set; }

    /// Goes up whenever the images are made again, so what reads them knows to point at the new ones.
    public int Version { get; private set; }

    /// Each cascade's slopes (xy) and their squares (zw); and its covariance (x), the Jacobian's partial sum (y) and its square (z).
    public IReadOnlyList<StorageImage> Slopes => _slopes;
    public IReadOnlyList<StorageImage> Shading => _shading;

    public WaterWaves()
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[5];
        for (var i = 0; i < 5; i++)
            bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = Cascades, StageFlags = VkShaderStageFlags.ComputeBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 5, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _layout = Pipelines.ComputeLayout(sizeof(Push), _setLayout);
        using var spectrum = Shader.Load("water_spectrum.comp");
        using var evolve = Shader.Load("water_evolve.comp");
        using var fft = Shader.Load("water_fft.comp");
        using var finish = Shader.Load("water_finish.comp");
        _spectrum = Pipelines.CreateCompute(spectrum, _layout);
        _evolve = Pipelines.CreateCompute(evolve, _layout);
        _fft = Pipelines.CreateCompute(fft, _layout);
        _finish = Pipelines.CreateCompute(finish, _layout);
    }

    /// The images made this many texels a side, if they aren't already (a power of two, at most 256).
    public void Ensure(int size)
    {
        if (Size == size)
            return;
        Release();
        Size = size;
        Version++;
        _spectrumDue = true;
        StorageImage[] Make(string name, bool mips) =>
            [.. Enumerable.Range(0, Cascades).Select(c => new StorageImage(size, size, 1, VkFormat.R16G16B16A16SFloat, mips, true, $"water.{name}{c}"))];
        (_spectra, _displacements, _derivatives) = (Make("spectrum", false), Make("displacement", false), Make("derivative", false));
        (_slopes, _shading) = (Make("slopes", true), Make("shading", true));

        var poolSize = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 5 * Cascades };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &poolSize };
        _pool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var images = stackalloc VkDescriptorImageInfo[5 * Cascades];
        var writes = new VkWriteDescriptorSet[5];
        var groups = new[] { _spectra, _displacements, _derivatives, _slopes, _shading };
        for (var b = 0; b < 5; b++)
        {
            for (var c = 0; c < Cascades; c++)
                images[b * Cascades + c] = new VkDescriptorImageInfo { ImageView = groups[b][c].View, ImageLayout = VkImageLayout.General };
            writes[b] = new VkWriteDescriptorSet
            {
                DstSet = _set, DstBinding = b, DescriptorCount = Cascades, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = images + b * Cascades,
            };
        }

        Gpu.Device.UpdateDescriptorSets(writes, []);
    }

    /// The waves worked out for now (seconds since the game began) in this wind (metres a second, east and south): the spectrum made
    /// again if the wind's changed, evolved, FFT'd, finished into the shading data and its mips. Outside any render pass.
    public void Run(CommandBuffer cmd, double seconds, double windX, double windZ)
    {
        if (Size == 0)
            return;
        var wind = (float)Math.Sqrt(windX * windX + windZ * windZ);
        var direction = (float)Math.Atan2(windZ, windX);
        var turned = MathF.Abs(MathF.IEEERemainder(direction - _windDirection, MathF.Tau));
        if (MathF.Abs(wind - _wind) > WindChanges || turned > TurnChanges)
        {
            (_wind, _windSpeed, _windDirection) = (wind, MathF.Max(wind, LeastWind), direction);
            _spectrumDue = true;
        }

        var grown = Math.Clamp((_wind - CalmBelow) / (FullFrom - CalmBelow), 0f, 1f);

        var whole = Math.Floor(seconds / 1024.0) * 1024.0;
        var rest = seconds - whole;
        var push = new Push
        {
            Size = Size, WindSpeed = _windSpeed, WindDirection = _windDirection,
            Time = new float4((float)whole, (float)Math.Floor(rest), (float)(rest - Math.Floor(rest)), 0f),
            Directionality = Directionality, Fetch = Fetch, Depth = Depth, Gravity = Gravity,
            Cascades = new float4(Sizes[0], Sizes[1], Sizes[2], grown * grown * (3f - 2f * grown)),
        };
        var groups = (Size + 7) / 8;
        var between = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        void Wait() => cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [between], [], []);
        // (Last frame's reads of the shading data done before it's written over.)
        var reads = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.TransferReadBit, DstAccessMask = VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [reads], [], []);

        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _layout, 0, [_set], []);
        if (_spectrumDue)
        {
            _spectrumDue = false;
            cmd.BindPipeline(VkPipelineBindPoint.Compute, _spectrum);
            cmd.PushConstants(_layout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
            cmd.Dispatch(groups, groups, Cascades);
            Wait();
        }

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _evolve);
        cmd.PushConstants(_layout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
        cmd.Dispatch(groups, groups, Cascades);
        Wait();

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _fft);
        foreach (var vertical in (ReadOnlySpan<int>)[0, 1])
        {
            push.Vertical = vertical;
            cmd.PushConstants(_layout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
            cmd.Dispatch(1, Size, Cascades);
            Wait();
        }

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _finish);
        cmd.PushConstants(_layout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
        cmd.Dispatch(groups, groups, Cascades);
        foreach (var image in _slopes.Concat(_shading))
            image.GenerateMips(cmd);
    }

    private void Release()
    {
        foreach (var image in _spectra.Concat(_displacements).Concat(_derivatives).Concat(_slopes).Concat(_shading))
            image.Dispose();
        (_spectra, _displacements, _derivatives, _slopes, _shading) = ([], [], [], [], []);
        var pool = _pool;
        _pool = default;
        if (!pool.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator));
        Size = 0;
    }

    public void Dispose()
    {
        Release();
        foreach (var pipeline in new[] { _spectrum, _evolve, _fft, _finish })
            Pipelines.Destroy(pipeline, default);
        var (layout, setLayout) = (_layout, _setLayout);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
