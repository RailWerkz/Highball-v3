using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.Numerics;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// How a lamp's seen from far off (FarLights), once its model's too small to see or no longer drawn: how far (metres; ViewDistance: as far
/// as the world's drawn; 0 not at all), how big its lens is (its radius, metres), how bright against a signal's lens, how far off the way
/// it points it's seen (the cosines of where that starts to fade and where it ends; both -1 all round), and whether it's seen by day. Flashes: a
/// signal's flashing lens (SignalMeshes.Lamps leaves it out while it's dark).
public readonly record struct FarLight(float Reach, float Size, float Bright, float Inner = -1f, float Outer = -1f, bool Day = false, bool Flashes = false)
{
    public const float ViewDistance = float.PositiveInfinity;
}

/// Lights seen from far off (far_light.vert, far_light.frag): each lamp with a FarLight a point of light, never under a pixel or two wide,
/// coming up as its own lens gets too small to see and going on after its model's gone: signals, tower lights, headlights, flashers, yard
/// masts. Each dimmer the further off it is and the thicker the air, hidden by what's in front of it, gone before the furthest it's seen
/// from. Taken as LocalLights goes through the lamps, one draw for them all: at most Most, the nearest.
public sealed unsafe class FarLights : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public float4 PlaceSize, Light;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Screen, Eye;
    }

    private const int Most = 4096;

    /// Where a light's as good as half as bright as near (metres), and the share of its reach it fades out over at the end.
    private const float HalfAt = 3500f, FadesOver = 0.15f;

    /// How bright those seen by day are at noon, against night.
    private const float ByDay = 0.3f;

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _depthLayout, _listLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly VkDescriptorPool _listPool;
    private readonly VkDescriptorSet _listSet;
    private readonly BufferEx _list;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1;

    private readonly List<(float Distance, Point Point)> _points = [];
    private readonly Point[] _gpu = new Point[Most];
    private ViewCone _view;
    private float _viewLimit, _on, _day;
    private int _count;

    public FarLights()
    {
        var depth = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        var depthInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &depth };
        _depthLayout = Gpu.Device.CreateDescriptorSetLayout(in depthInfo, Gpu.Device.VkAllocator);
        var list = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit };
        var listInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &list };
        _listLayout = Gpu.Device.CreateDescriptorSetLayout(in listInfo, Gpu.Device.VkAllocator);
        _list = Buffers.Create(Most * sizeof(Point), VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "farlights.list");
        var poolSize = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 1 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &poolSize };
        _listPool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        var listLayout = _listLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _listPool, DescriptorSetCount = 1, SetLayouts = &listLayout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _listSet = sets[0];
        var bufferInfo = new VkDescriptorBufferInfo { Buffer = _list.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(Most * sizeof(Point)) };
        Gpu.Device.UpdateDescriptorSets([new VkWriteDescriptorSet { DstSet = _listSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &bufferInfo }], []);

        _layout = Pipelines.Layout(sizeof(Push), _depthLayout, Sky.SetLayout, SunShadows.SetLayout, _listLayout, TextureBinding.SetLayout);
        using var vert = Shader.Load("far_light.vert");
        using var frag = Shader.Load("far_light.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
    }

    /// The frame's points started: none yet. viewLimit: how far the world's drawn (metres).
    public void Begin(Camera camera, float aspect, Sky sky, double viewLimit)
    {
        _points.Clear();
        _view = camera.View(aspect);
        _viewLimit = viewLimit > 0.0 ? (float)viewLimit : 20000f;
        _on = LocalLights.LampsOn(sky.RealSunDirection);
        _day = ByDay + (1f - ByDay) * LocalLights.InDaylight(sky);
    }

    /// A lamp taken in, if it's one seen from far off, from here and now; place: from the camera.
    public void Add(in Lamp lamp, float3 place)
    {
        var far = lamp.Far;
        var strength = far.Bright * (far.Day ? _day : _on);
        if (far.Reach <= 0f || strength <= 0f)
            return;
        var reach = MathF.Min(far.Reach, _viewLimit);
        var squared = MathEx.Dot(place, place);
        if (squared >= reach * reach || squared < 1f || !_view.Sees(place, 2f))
            return;
        var distance = MathF.Sqrt(squared);
        if (far.Outer > -0.99f)
            strength *= Smooth(far.Outer, far.Inner, MathEx.Dot(lamp.Facing, place) / -distance);
        strength *= (1f - Smooth(reach * (1f - FadesOver), reach, distance)) / (1f + distance * distance / (HalfAt * HalfAt));
        var most = MathF.Max(lamp.Light.X, MathF.Max(lamp.Light.Y, lamp.Light.Z));
        if (strength > 0.002f && most > 0f)
            _points.Add((distance, new Point { PlaceSize = new float4(place, far.Size), Light = new float4(lamp.Light / most, strength) }));
    }

    private static float Smooth(float a, float b, float x)
    {
        var t = Math.Clamp((x - a) / MathF.Max(b - a, 1e-4f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// The points copied up: outside any render pass, after the lamps have all been through Add.
    public void Upload(CommandBuffer cmd)
    {
        if (_points.Count > Most)
            _points.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        _count = Math.Min(_points.Count, Most);
        if (_count == 0)
            return;
        for (var k = 0; k < _count; k++)
            _gpu[k] = _points[k].Point;
        // (Nothing in flight still reading the last frame's while these are written.)
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.VertexShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);
        var bytes = MemoryMarshal.AsBytes(_gpu.AsSpan(0, _count));
        for (var offset = 0; offset < bytes.Length; offset += 65536)
            cmd.UpdateBuffer(_list.VkBuffer, ByteSize.Of(offset), bytes.Slice(offset, Math.Min(65536, bytes.Length - offset)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// Draws them over the picture (inside the target's blend pass, BeginBlend: its depth readable); size the picture's, in pixels;
    /// exposure: what the picture measured last frame, as the lit lenses take it (model.frag).
    public void Draw(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, int2 size, Sky sky, SunShadows shadows, TextureBinding exposure)
    {
        if (_count == 0)
            return;
        // (The set binding the world's depth: made again when the target is.)
        target.DepthSet(_depthLayout, ref _pool, ref _set, ref _builtFor);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 3, [_listSet], []);
        exposure.Bind(cmd, _layout, 4);
        cmd.PushConstants(_layout, Stages, ByteSize.Zero, new Push
        {
            ViewProjection = camera.JitteredViewProjection(aspect),
            Screen = new float4(size.X, size.Y, 1f / MathF.Tan(camera.FieldOfView * 0.5f), camera.Near),
            Eye = new float4((float)camera.Y, 0f, 0f, 0f),
        });
        cmd.Draw(6, _count, 0, 0);
    }

    public void Dispose()
    {
        var (pool, listPool, depthLayout, listLayout, layout, list) = (_pool, _listPool, _depthLayout, _listLayout, _layout, _list);
        Pipelines.Destroy(_pipeline, default);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorPool(listPool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(depthLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(listLayout, Gpu.Device.VkAllocator);
            list.Dispose();
        });
    }
}

/// The blinking of towers' red lights, as the FAA has its flashing red ones with bulbs (L-864 and L-810(F), AC 150/5345-43J table 3-5): 30 a
/// minute, lit for between a half and two thirds of each, dark (under a tenth) for a third at least; all of one tower's together (AC 70/7460-1M), each tower at its
/// own time (Phase, by where it stands: its glass has the same, TieInstance.At's). model.frag's beaconLit is Lit's twin.
public static class TowerBlink
{
    private const double Seconds = 2.0;

    /// How far through a blink a tower of phase 0 is now (0 to 1).
    public static float Cycle => (float)(RailWerkz.Core.Time.Time.Now / Seconds % 1.0);

    /// A tower's own time in it, by where it stands in its tile (metres from its corner).
    public static float Phase(float x, float z) => TieInstance.At(new float3(x, 0f, z), (0.0, 1.0)).TopSeed.W;

    /// How brightly a tower's lights are lit now.
    public static float Lit(float phase)
    {
        var t = (Cycle + phase) % 1f;
        static float Smooth(float a, float b, float x)
        {
            var s = Math.Clamp((x - a) / (b - a), 0f, 1f);
            return s * s * (3f - 2f * s);
        }

        return Smooth(0f, 0.08f, t) * (1f - Smooth(0.54f, 0.66f, t));
    }
}
