using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The glare of bright lamps shining at the camera (flare.vert, flare.frag; LocalLights.Glaring): a hot core and a halo round each, spread
/// wider and brighter the more fog and dust its light comes through (the light in the air, Atmospherics), so headlights coming at you in
/// fog bloom as they do; and with Lens flare on, a starburst and the lens's ghosts. Drawn over the world's picture (its bloom spreads it
/// further), each only as much as it shows past what's in front of it (flare_shows.comp), changing over a moment, not at once. Its cost is the few lamps glaring, whatever the map.
public sealed unsafe class Flare : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Place, Light, Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LookPush
    {
        public float4x4 ViewProjection;
        public float4 Place, Screen, Which;
    }

    /// A lamp glaring, from frame to frame: where it is (the world's metres, as the camera's), its light reaching the eye, how far its glare
    /// has come up (0 to 1), its place in the list of how much of each shows, and whether that's been looked at yet.
    private sealed class Glare
    {
        public double X, Y, Z;
        public float3 Light;
        public float Up;
        public int Slot;
        public bool New = true, Here;
    }

    /// The most kept at once: those glaring, and those fading out as others take their place.
    private const int MostKept = LocalLights.MostGlaring * 2;

    /// How long a glare takes to come up or go (seconds); and how many places past the last a lamp already glaring keeps on for (two as
    /// bright as each other don't take turns).
    private const float Fades = 0.12f;
    private const int Holds = 4;

    private readonly List<Glare> _kept = [];
    private readonly Stack<int> _free = new(Enumerable.Range(0, MostKept));
    private readonly List<bool> _taken = [];
    private int _frame;

    /// How many quads each lamp draws: its glare, and the ghosts with lens flare on.
    private const int Ghosts = 4;

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly VkDescriptorSetLayout _showsLayout;
    private readonly VkDescriptorPool _showsPool;
    private readonly VkDescriptorSet _showsSet;
    private readonly BufferEx _shows;
    private readonly VkPipelineLayout _lookLayout;
    private readonly VkPipeline _look;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1;

    public Flare()
    {
        var binding = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        var list = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.ComputeBit };
        var listInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &list };
        _showsLayout = Gpu.Device.CreateDescriptorSetLayout(in listInfo, Gpu.Device.VkAllocator);
        _shows = Buffers.Create(MostKept * sizeof(float), VkBufferUsageFlags.StorageBufferBit, MemoryPreference.PreferGpu, "flare.shows");
        var poolSize = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 1 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &poolSize };
        _showsPool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        var showsLayout = _showsLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _showsPool, DescriptorSetCount = 1, SetLayouts = &showsLayout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _showsSet = sets[0];
        var bufferInfo = new VkDescriptorBufferInfo { Buffer = _shows.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(MostKept * sizeof(float)) };
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = _showsSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &bufferInfo }], []);
        _lookLayout = Pipelines.ComputeLayout(sizeof(LookPush), _setLayout, _showsLayout);
        using (var look = Shader.Load("flare_shows.comp"))
            _look = Pipelines.CreateCompute(look, _lookLayout);

        _layout = Pipelines.Layout(sizeof(Push), _showsLayout, Sky.SetLayout, SunShadows.SetLayout);
        using var vert = Shader.Load("flare.vert");
        using var frag = Shader.Load("flare.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
    }

    /// The frame's glaring lamps taken in, each told from the last frame's by where it is, and how much of each shows looked at on the GPU:
    /// after the world's drawn, its depth readable, outside any render pass; size the picture's, in pixels.
    public void Look(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, int2 size, LocalLights lights)
    {
        var passed = MathF.Min((float)Time.RealDelta, 0.1f);
        Keep(camera, lights.Glaring, passed);
        if (_kept.Count == 0)
            return;
        // (The set binding the world's depth: made again when the target is.)
        target.DepthSet(_setLayout, ref _pool, ref _set, ref _builtFor);
        var before = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [before], [], []);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _look);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _lookLayout, 0, [_set, _showsSet], []);
        var viewProjection = camera.JitteredViewProjection(aspect);
        _frame = (_frame + 1) % 1024;
        foreach (var glare in _kept)
        {
            var push = new LookPush
            {
                ViewProjection = viewProjection,
                Place = new float4(From(camera, glare), camera.Near),
                Screen = new float4(aspect, 1f / MathF.Max(size.X, 1), 1f / MathF.Max(size.Y, 1), passed),
                Which = new float4(glare.Slot, glare.New ? 1f : 0f, _frame * 2.399f % MathF.Tau, 0f),
            };
            glare.New = false;
            cmd.PushConstants(_lookLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
            cmd.Dispatch(1, 1, 1);
        }

        var after = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.VertexShaderBit, VkDependencyFlags.None, [after], [], []);
    }

    private static float3 From(Camera camera, Glare glare) => new((float)(glare.X - camera.X), (float)(glare.Y - camera.Y), (float)(glare.Z - camera.Z));

    /// The frame's glaring lamps (brightest first) matched with those kept: one that's stood still by its place, then one that's moved by the
    /// nearest to where it was. The brightest come up, those that lost their place or went out go down, over a moment.
    private void Keep(Camera camera, List<(float3 Place, float3 Light)> glaring, float passed)
    {
        _taken.Clear();
        foreach (var _ in glaring)
            _taken.Add(false);
        foreach (var glare in _kept)
            glare.Here = false;
        var moved = 1.0 + 60.0 * passed;
        foreach (var near in (ReadOnlySpan<double>)[0.01, moved])
            foreach (var glare in _kept)
            {
                if (glare.Here)
                    continue;
                var (best, least) = (-1, near * near);
                var last = From(camera, glare);
                for (var i = 0; i < glaring.Count; i++)
                {
                    var off = glaring[i].Place - last;
                    var squared = off.X * off.X + off.Y * off.Y + off.Z * off.Z;
                    if (!_taken[i] && squared < least)
                        (best, least) = (i, squared);
                }

                if (best < 0)
                    continue;
                var (place, light) = glaring[best];
                (glare.X, glare.Y, glare.Z, glare.Light) = (camera.X + place.X, camera.Y + place.Y, camera.Z + place.Z, light);
                _taken[best] = true;
                glare.Here = best < LocalLights.MostGlaring + Holds;
            }

        for (var k = _kept.Count - 1; k >= 0; k--)
        {
            var glare = _kept[k];
            glare.Up = Math.Clamp(glare.Up + (glare.Here ? passed : -passed) / Fades, 0f, 1f);
            if (glare.Here || glare.Up > 0f)
                continue;
            _free.Push(glare.Slot);
            _kept.RemoveAt(k);
        }

        for (var i = 0; i < Math.Min(glaring.Count, LocalLights.MostGlaring) && _free.Count > 0; i++)
            if (!_taken[i])
            {
                var (place, light) = glaring[i];
                _kept.Add(new Glare { X = camera.X + place.X, Y = camera.Y + place.Y, Z = camera.Z + place.Z, Light = light, Up = Math.Min(passed / Fades, 1f), Slot = _free.Pop() });
            }
    }

    /// Draws each glaring lamp's glare (inside the target's blend pass, BeginBlend, after Look), the sky and shadows bound for the light in
    /// the air; size the picture's, in pixels.
    public void Draw(CommandBuffer cmd, Camera camera, float aspect, int2 size, Sky sky, SunShadows shadows)
    {
        if (_kept.Count == 0)
            return;
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_showsSet], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        var lensFlare = RailWerkz.Core.Settings.Settings.Current.LensFlare;
        var viewProjection = camera.JitteredViewProjection(aspect);
        foreach (var glare in _kept)
        {
            var push = new Push
            {
                ViewProjection = viewProjection,
                Place = new float4(From(camera, glare), camera.Near),
                Light = new float4(glare.Light * glare.Up, lensFlare ? 1f : 0f),
                Screen = new float4(aspect, 1f / MathF.Max(size.X, 1), 1f / MathF.Max(size.Y, 1), glare.Slot),
            };
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            cmd.Draw(6, lensFlare ? 1 + Ghosts : 1, 0, 0);
        }
    }

    public void Dispose()
    {
        var (pool, layout, setLayout) = (_pool, _layout, _setLayout);
        var (showsPool, showsLayout, shows, lookLayout) = (_showsPool, _showsLayout, _shows, _lookLayout);
        Pipelines.Destroy(_pipeline, default);
        Pipelines.Destroy(_look, default);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyDescriptorPool(showsPool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(lookLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(showsLayout, Gpu.Device.VkAllocator);
            shows.Dispose();
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
