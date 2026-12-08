using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The glare of bright lamps shining at the camera (flare.vert, flare.frag; LocalLights.Glaring): a hot core and a halo round each, spread
/// wider and brighter the more fog and dust its light comes through (the light in the air, Atmospherics), so headlights coming at you in
/// fog bloom as they do; and with Lens flare on, a starburst and the lens's ghosts. Drawn over the world's picture (its bloom spreads it
/// further), each only as much as it shows past what's in front of it. Its cost is the few lamps glaring, whatever the map.
public sealed unsafe class Flare : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Place, Light, Screen;
    }

    /// How many quads each lamp draws: its glare, and the ghosts with lens flare on.
    private const int Ghosts = 4;

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _builtFor = -1;

    public Flare()
    {
        var binding = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _layout = Pipelines.Layout(sizeof(Push), _setLayout, Sky.SetLayout, SunShadows.SetLayout);
        using var vert = Shader.Load("flare.vert");
        using var frag = Shader.Load("flare.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, Blend = true,
            SingleSample = true, DepthFormat = VkFormat.Undefined,
        });
    }

    /// Draws each glaring lamp's glare (inside the target's blend pass, BeginBlend: its depth readable), the sky and shadows bound for the
    /// light in the air; size the picture's, in pixels.
    public void Draw(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, int2 size, Sky sky, SunShadows shadows, LocalLights lights)
    {
        if (lights.Glaring.Count == 0)
            return;
        // (The set binding the world's depth: made again when the target is.)
        target.DepthSet(_setLayout, ref _pool, ref _set, ref _builtFor);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        sky.Bind(cmd, _layout);
        shadows.Bind(cmd, _layout);
        var lensFlare = RailWerkz.Core.Settings.Settings.Current.LensFlare;
        var viewProjection = camera.JitteredViewProjection(aspect);
        foreach (var (place, light) in lights.Glaring)
        {
            var push = new Push
            {
                ViewProjection = viewProjection,
                Place = new float4(place, camera.Near),
                Light = new float4(light, lensFlare ? 1f : 0f),
                Screen = new float4(aspect, 1f / MathF.Max(size.X, 1), 1f / MathF.Max(size.Y, 1), 0f),
            };
            cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
            cmd.Draw(6, lensFlare ? 1 + Ghosts : 1, 0, 0);
        }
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
