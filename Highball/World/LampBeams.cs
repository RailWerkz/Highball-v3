using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The beams in the air of the lamps that matter most (LocalLights.Beams: a train's own headlights first, then the nearest other
/// spotlights), worked out for each pixel (lamp_beams.frag) instead of in Atmospherics' froxels, which leave them out: near its lamp a
/// beam's far thinner than a froxel, so there it came out in blocks that flickered. Along each pixel's ray only where it's inside one of
/// their cones, a few samples where the light's strongest, jittered each frame for the temporal pass. Drawn over the picture after the
/// clouds, while the light in the air's on. Its cost is the screen the beams cover, at most MostBeams lamps, whatever the map.
public sealed unsafe class LampBeams : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4 Right, Up, Forward, Fog, Dust;
        public uint Lamp0, Lamp1, Lamp2, Lamp3, Lamp4, Lamp5, Lamp6, Lamp7;
        public float4 Counts;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1;
    private long _frame;

    public LampBeams()
    {
        var binding = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _layout = Pipelines.Layout(sizeof(Push), _setLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout);
        using var vert = Shader.Load("fullscreen.vert");
        using var frag = Shader.Load("lamp_beams.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
    }

    /// Draws the beams (inside the target's blend pass, BeginBlend: its depth readable), with what's in the air as air has it this frame;
    /// none while the light in the air's off or no lamp makes a beam.
    public void Draw(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, Sky sky, SunShadows shadows, LocalLights lights, Atmospherics air)
    {
        var beams = lights.Beams;
        if (beams.Count == 0 || air.Volume is null)
            return;
        // (The set binding the world's depth: made again when the target is.)
        target.DepthSet(_setLayout, ref _pool, ref _set, ref _builtFor);
        _frame++;
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        uint At(int k) => k < beams.Count ? (uint)beams[k] : 0u;
        var (fog, dust) = air.Medium;
        var push = new Push
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, camera.Near),
            Fog = fog,
            Dust = dust,
            Lamp0 = At(0), Lamp1 = At(1), Lamp2 = At(2), Lamp3 = At(3), Lamp4 = At(4), Lamp5 = At(5), Lamp6 = At(6), Lamp7 = At(7),
            Counts = new float4(Math.Min(beams.Count, LocalLights.MostBeams), _frame % 4096, 0f, 0f),
        };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        lights.Bind(cmd, _layout, 3);
        cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
        cmd.Draw(3, 1, 0, 0);
    }

    public void Dispose()
    {
        var (pool, layout, setLayout) = (_pool, _layout, _setLayout);
        Pipelines.Destroy(_pipeline, default);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
