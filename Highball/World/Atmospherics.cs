using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.Sim;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The light in the air (Volumetric lighting): a grid of froxels over the view, its slices further apart the further out, from Near to
/// Far. Each frame every froxel's air is worked out (froxel_inject.comp: fog lying low, haze, dust kicked up near the ground and behind
/// trains, rain or snow falling) and the light it scatters towards the eye (the sun through its shadows, the sky, every lamp through its
/// beam and, for the few that cast them, its shadow), blended with what last frame found at the same place; then it's gathered from the
/// eye out (froxel_integrate.comp) into Volume, which everything drawn takes at its own depth (weather.glsl's applyAir): fog, sun shafts
/// through the trees and a headlight's beam in the mist all come from the one pass. Past Far, the sky's haze (atmosphere.glsl's applyFog)
/// carries on, thickened by the weather (Extinction). Its cost is the grid's, whatever's in the world. In place of the screen's god rays.
public sealed unsafe class Atmospherics : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct InjectPush
    {
        public float4 Right, Up, Forward, Depths, Fog, Dust;
        public float4x4 Previous;
        public float4 Moved;
    }

    /// The Volumetric lighting setting's grids, Low to Ultra (Off before them): froxels across, down, and slices.
    private static readonly (int X, int Y, int Z)[] Levels = [(96, 54, 48), (128, 72, 64), (160, 90, 64), (192, 108, 96)];

    /// The nearest slice and the furthest (metres).
    public const float Near = 0.75f, Far = 700f;

    /// How much of last frame's each froxel keeps.
    private const float Kept = 0.88f;

    private const VkShaderStageFlags Stage = VkShaderStageFlags.ComputeBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _injectLayout, _integrateLayout;
    private readonly VkPipeline _inject, _integrate;
    private StorageImage?[] _injected = new StorageImage?[2];
    private VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _injectSets = new VkDescriptorSet[2], _integrateSets = new VkDescriptorSet[2];
    private int _level = -1, _current;
    private float4x4 _previous;
    private (double X, double Y, double Z) _previousCamera;
    private bool _historyValid;
    private long _frame;

    /// What's drawn reads: rgb what's scattered in towards the eye, a what of the light behind gets through (none while it's off).
    public StorageImage? Volume { get; private set; }

    /// Where its slices are, for what reads it (SunShadows.UseAir): near, far, slices, on.
    public float4 Area => Volume is null ? default : new float4(Near, Far, Volume.Depth, 1f);

    /// What's in the air this frame, as froxel_inject.comp takes it (its Fog and Dust), for what else lights it (LampBeams).
    public (float4 Fog, float4 Dust) Medium { get; private set; }

    private static int LevelIndex => Math.Clamp(RailWerkz.Core.Settings.Settings.Current.VolumetricLights, 0, Levels.Length);

    public Atmospherics()
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[2];
        bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = Stage };
        bindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = Stage };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 2, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _injectLayout = Pipelines.ComputeLayout(sizeof(InjectPush), _setLayout, Sky.SetLayout, SunShadows.SetLayout, LocalLights.SetLayout);
        _integrateLayout = Pipelines.ComputeLayout(16, _setLayout);
        using (var inject = Shader.Load("froxel_inject.comp"))
            _inject = Pipelines.CreateCompute(inject, _injectLayout);
        using var integrate = Shader.Load("froxel_integrate.comp");
        _integrate = Pipelines.CreateCompute(integrate, _integrateLayout);
    }

    /// How thick the weather makes the air (per metre; visibility is about 3.9 over it): fog (a setting of 1 leaves 50 m, of a half some
    /// 1 km), rain and snow (hard snow leaves a couple of hundred metres, hard rain a kilometre or two); and the share of fog in that.
    public static (float Fog, float Falling) Extinction(WeatherState w)
    {
        var fog = w.Fog <= 0f ? 0f : 3.912f / MathF.Exp(MathF.Log(20000f) + (MathF.Log(50f) - MathF.Log(20000f)) * w.Fog);
        var visibility = w.Snowing ? 20000f + (220f - 20000f) * w.Rate : w.Raining ? 20000f + (1200f - 20000f) * w.Rate : float.PositiveInfinity;
        return (fog, float.IsInfinity(visibility) ? 0f : 3.912f / visibility);
    }

    /// Its images at the setting's size, and the sets that bind them: made again when that changes; none while it's off.
    private void Build(int level)
    {
        if (level == _level)
            return;
        _level = level;
        _historyValid = false;
        var old = _pool;
        if (!old.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        _pool = default;
        _injected[0]?.Dispose();
        _injected[1]?.Dispose();
        Volume?.Dispose();
        (_injected[0], _injected[1], Volume) = (null, null, null);
        if (level == 0)
            return;

        var (x, y, z) = Levels[level - 1];
        _injected[0] = new StorageImage(x, y, z, VkFormat.R16G16B16A16SFloat, false, false, "air.injected0");
        _injected[1] = new StorageImage(x, y, z, VkFormat.R16G16B16A16SFloat, false, false, "air.injected1");
        Volume = new StorageImage(x, y, z, VkFormat.R16G16B16A16SFloat, false, false, "air.volume");

        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 4 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 4, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var layouts = stackalloc VkDescriptorSetLayout[4] { layout, layout, layout, layout };
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 4, SetLayouts = layouts };
        var sets = new VkDescriptorSet[4];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        (_injectSets[0], _injectSets[1], _integrateSets[0], _integrateSets[1]) = (sets[0], sets[1], sets[2], sets[3]);

        const VkDescriptorType storage = VkDescriptorType.StorageImage, sampled = VkDescriptorType.CombinedImageSampler;
        for (var k = 0; k < 2; k++)
        {
            var (now, before) = (_injected[k]!, _injected[1 - k]!);
            var write = new VkDescriptorImageInfo { ImageView = now.View, ImageLayout = VkImageLayout.General };
            var history = new VkDescriptorImageInfo { Sampler = before.Sampler, ImageView = before.View, ImageLayout = VkImageLayout.General };
            var volume = new VkDescriptorImageInfo { ImageView = Volume.View, ImageLayout = VkImageLayout.General };
            var read = new VkDescriptorImageInfo { Sampler = now.Sampler, ImageView = now.View, ImageLayout = VkImageLayout.General };
            Gpu.Device.UpdateDescriptorSets(
            [
                new VkWriteDescriptorSet { DstSet = _injectSets[k], DstBinding = 0, DescriptorCount = 1, DescriptorType = storage, ImageInfo = &write },
                new VkWriteDescriptorSet { DstSet = _injectSets[k], DstBinding = 1, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &history },
                new VkWriteDescriptorSet { DstSet = _integrateSets[k], DstBinding = 0, DescriptorCount = 1, DescriptorType = storage, ImageInfo = &volume },
                new VkWriteDescriptorSet { DstSet = _integrateSets[k], DstBinding = 1, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &read },
            ], []);
        }
    }

    /// Its images made (or let go) as the setting has it: before the shadows' set's made for the frame (SunShadows.UseAir).
    public void Prepare() => Build(LevelIndex);

    /// The froxels worked out for this frame and gathered into Volume, with the sun's shadows, the lamps (and their shadows) and the sky
    /// as they are this frame (after they're ready: outside any render pass, before the world's drawn). dust: how much dust's kicked up
    /// round the camera (0 to 1: yards and dirt roads, trains running by).
    public void Run(CommandBuffer cmd, Camera camera, float aspect, Sky sky, SunShadows shadows, LocalLights lights, WeatherState weather, float dust)
    {
        Build(LevelIndex);
        if (Volume is null)
            return;

        _frame++;
        _current = 1 - _current;
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var (fog, falling) = Extinction(weather);
        // (The haze a clear day has near the ground anyway, a little more in damp air.)
        var haze = 0.00002f + 0.00006f * weather.Humidity;
        // (Golden-ratio steps along the slices, so over a few frames every depth in each is sampled.)
        var jitter = (float)(_frame * 0.618034 % 1.0);
        var push = new InjectPush
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, jitter),
            Depths = new float4(Near, Far, Volume.Depth, _historyValid ? Kept : 0f),
            Fog = new float4(fog, (float)(_groundUnder + weather.FogHeight - camera.Y), haze, falling),
            Dust = new float4(0.0004f * Math.Clamp(dust, 0f, 1f) * (1f - weather.Wetness), 0.55f, 1f, 1f),
            Previous = _previous,
            Moved = new float4((float)(camera.X - _previousCamera.X), (float)(camera.Y - _previousCamera.Y), (float)(camera.Z - _previousCamera.Z), 0f),
        };

        // (This frame's world done reading last frame's before it's written over.)
        var before = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit,
            VkDependencyFlags.None, [before], [], []);
        var (x, y, z) = (Volume.Width, Volume.Height, Volume.Depth);
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _inject);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _injectLayout, 0, [_injectSets[_current]], []);
        sky.BindCompute(cmd, _injectLayout);
        shadows.BindCompute(cmd, _injectLayout);
        lights.BindCompute(cmd, _injectLayout, 3);
        cmd.PushConstants(_injectLayout, Stage, ByteSize.Zero, push);
        Medium = (push.Fog, push.Dust);
        cmd.Dispatch((x + 7) / 8, (y + 7) / 8, z);
        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [done], [], []);

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _integrate);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _integrateLayout, 0, [_integrateSets[_current]], []);
        cmd.PushConstants(_integrateLayout, Stage, ByteSize.Zero, new float4(Near, Far, z, 0f));
        cmd.Dispatch((x + 7) / 8, (y + 7) / 8, 1);
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None, [done], [], []);

        _previous = camera.ViewProjection(aspect);
        _previousCamera = (camera.X, camera.Y, camera.Z);
        _historyValid = true;
    }

    /// The ground's height under the camera (world metres), for where fog's top is.
    private double _groundUnder;

    /// The ground under the camera, once a frame before Run (fog's height is over the ground, not the camera).
    public void GroundUnder(double height) => _groundUnder = height;

    public void Dispose()
    {
        _injected[0]?.Dispose();
        _injected[1]?.Dispose();
        Volume?.Dispose();
        var (pool, inject, integrate, setLayout) = (_pool, _injectLayout, _integrateLayout, _setLayout);
        Pipelines.Destroy(_inject, default);
        Pipelines.Destroy(_integrate, default);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(inject, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(integrate, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
