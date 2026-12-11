using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Ground-truth ambient occlusion: how much of the sky each point of the world sees past what's round it (under a train, between ties
/// and rails, in a building's corners), worked out from the world's depth once it's drawn (gtao.comp, at a share of its size the Ambient
/// occlusion setting picks), smoothed (gtao_blur.comp: round each point, and over the frames) into Image. The world reads it the next frame, each point finding itself where it
/// was then (shadows.glsl's screenOcclusion, through the shadows' set): there's no depth drawn before the world for it to come from. It
/// takes from the sky's light alone, never the sun's. The cost is the screen's size only, whatever's in the world.
public sealed unsafe class Gtao : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4 Right;   // across the view, scaled to its edge
        public float4 Up;      // up the view, scaled to its edge
        public float4 Forward; // w: the near distance
        public float4 Look;    // x: how far it looks (metres); y: steps each way; z: slices; w: the world's pixels a side for each of these
        public float4 Shade;   // x: how much deeper (the power the open share's raised to); y: this frame's turn of the pattern; z: 1 when there's a last frame's
        public float4x4 Previous; // last frame's view and projection (relative to its camera)
        public float4 Moved;   // how far the camera's moved since
    }

    /// The Ambient occlusion setting's levels, Low to Ultra (Off before them): the world's pixels a side for each of these, the steps each
    /// way along a slice, and the slices.
    private static readonly (int Scale, int Steps, int Slices)[] Levels = [(2, 4, 1), (2, 6, 2), (2, 8, 3), (1, 8, 4)];

    /// How far round a point it looks (metres), and how much deeper the open share's made.
    private const float Radius = 1.6f, Power = 1.5f;

    private const VkShaderStageFlags Stage = VkShaderStageFlags.ComputeBit;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _occlusion, _blur;
    private StorageImage? _raw, _history;
    private StorageImage? _motion;
    private bool _hasHistory;
    private long _frame;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _occlusionSet, _blurSet;
    private (int Version, int Scale) _built = (-1, -1);

    /// What the world reads (r: what's open, 1 all to 0 none; g: its point's distance from the eye then), once it's been worked out.
    public StorageImage? Image { get; private set; }

    private static int LevelIndex => RailWerkz.Core.Settings.Settings.Current.AmbientOcclusion;

    /// Whether the setting has it on.
    public static bool Enabled => LevelIndex > 0;

    public Gtao()
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[5];
        bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = Stage };
        for (var k = 1; k < 3; k++)
            bindings[k] = new VkDescriptorSetLayoutBinding { Binding = k, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = Stage };
        bindings[3] = bindings[1] with { Binding = 3 };
        bindings[4] = bindings[0] with { Binding = 4 };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 5, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _layout = Pipelines.ComputeLayout(sizeof(Push), _setLayout);
        using (var occlusion = Shader.Load("gtao.comp"))
            _occlusion = Pipelines.CreateCompute(occlusion, _layout);
        using var blur = Shader.Load("gtao_blur.comp");
        _blur = Pipelines.CreateCompute(blur, _layout);
    }

    /// Its images at the world's size over the level's scale, and the sets that bind them: made again when that changes.
    private void Build(RenderTarget target, int scale, StorageImage motion)
    {
        if (_built == (target.Version, scale) && Image is not null && ReferenceEquals(_motion, motion))
            return;
        (_motion, _hasHistory) = (motion, false);
        _built = (target.Version, scale);
        var old = _pool;
        if (!old.IsNull())
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        _raw?.Dispose();
        _history?.Dispose();
        Image?.Dispose();
        var (w, h) = (Math.Max(1, target.Size.X / scale), Math.Max(1, target.Size.Y / scale));
        _raw = new StorageImage(w, h, 1, VkFormat.R16G16B16A16SFloat, false, false, "gtao.raw");
        Image = new StorageImage(w, h, 1, VkFormat.R16G16B16A16SFloat, false, false, "gtao");
        _history = new StorageImage(w, h, 1, VkFormat.R16G16B16A16SFloat, false, false, "gtao.history");

        var sizes = stackalloc VkDescriptorPoolSize[2];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 4 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 6 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 2, PoolSizeCount = 2, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var layouts = stackalloc VkDescriptorSetLayout[2] { layout, layout };
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 2, SetLayouts = layouts };
        var sets = new VkDescriptorSet[2];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        (_occlusionSet, _blurSet) = (sets[0], sets[1]);

        var rawOut = new VkDescriptorImageInfo { ImageView = _raw.View, ImageLayout = VkImageLayout.General };
        var imageOut = new VkDescriptorImageInfo { ImageView = Image.View, ImageLayout = VkImageLayout.General };
        var rawIn = new VkDescriptorImageInfo { Sampler = _raw.Sampler, ImageView = _raw.View, ImageLayout = VkImageLayout.General };
        var depth = new VkDescriptorImageInfo { Sampler = target.DepthSampler, ImageView = target.DepthView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal };
        var historyIn = new VkDescriptorImageInfo { Sampler = _history.Sampler, ImageView = _history.View, ImageLayout = VkImageLayout.General };
        var motionIn = new VkDescriptorImageInfo { ImageView = motion.View, ImageLayout = VkImageLayout.General };
        const VkDescriptorType storage = VkDescriptorType.StorageImage, sampled = VkDescriptorType.CombinedImageSampler;
        Gpu.Device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet { DstSet = _occlusionSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = storage, ImageInfo = &rawOut },
            new VkWriteDescriptorSet { DstSet = _occlusionSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &depth },
            new VkWriteDescriptorSet { DstSet = _occlusionSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &rawIn },
            new VkWriteDescriptorSet { DstSet = _blurSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = storage, ImageInfo = &imageOut },
            new VkWriteDescriptorSet { DstSet = _blurSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &depth },
            new VkWriteDescriptorSet { DstSet = _blurSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &rawIn },
            new VkWriteDescriptorSet { DstSet = _blurSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = sampled, ImageInfo = &historyIn },
            new VkWriteDescriptorSet { DstSet = _blurSet, DstBinding = 4, DescriptorCount = 1, DescriptorType = storage, ImageInfo = &motionIn },
        ], []);
    }

    /// Works it out from the world's depth (drawn this frame and readable: after RenderTarget.End), for the world to read next frame.
    /// motion: how what moves has moved since last frame (MotionVectors.Image, readable by compute); previous, moved, made: last frame's
    /// view and projection, how far the camera's moved since, and whether this was worked out then. Outside any render pass. Whether it
    /// did (the setting has it on).
    public bool Run(CommandBuffer cmd, RenderTarget target, Camera camera, float aspect, StorageImage motion, float4x4 previous, float3 moved, bool made)
    {
        if (!Enabled)
            return false;
        var level = Levels[Math.Clamp(LevelIndex - 1, 0, Levels.Length - 1)];
        Build(target, level.Scale, motion);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var push = new Push
        {
            Right = new float4(camera.Right * (tanY * aspect), 0f),
            Up = new float4(camera.Up * tanY, 0f),
            Forward = new float4(camera.Forward, camera.Near),
            Look = new float4(Radius, level.Steps, level.Slices, level.Scale),
            Shade = new float4(Power, (float)(_frame++ * 0.618034 % 1.0), made && _hasHistory ? 1f : 0f, 0f),
            Previous = previous,
            Moved = new float4(moved, 0f),
        };

        // (This frame's world done reading what last frame wrote, before it's written over.)
        var before = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit,
            VkDependencyFlags.None, [before], [], []);
        var (w, h) = (Image!.Width, Image.Height);
        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        foreach (var (pipeline, set) in (ReadOnlySpan<(VkPipeline, VkDescriptorSet)>)[(_occlusion, _occlusionSet), (_blur, _blurSet)])
        {
            cmd.BindPipeline(VkPipelineBindPoint.Compute, pipeline);
            cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _layout, 0, [set], []);
            cmd.PushConstants(_layout, Stage, ByteSize.Zero, push);
            cmd.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
            cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit,
                VkDependencyFlags.None, [done], [], []);
        }

        // (Kept for next frame's.)
        var copying = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit | VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.TransferReadBit | VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [copying], [], []);
        var layers = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
        var blit = new VkImageBlit { SrcSubresource = layers, DstSubresource = layers };
        blit.SrcOffsets[1] = blit.DstOffsets[1] = new VkOffset3D { X = w, Y = h, Z = 1 };
        cmd.BlitImage(Image.VkImage, VkImageLayout.General, _history!.VkImage, VkImageLayout.General, [blit], VkFilter.Nearest);
        var copied = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [copied], [], []);
        _hasHistory = true;
        return true;
    }

    public void Dispose()
    {
        _raw?.Dispose();
        _history?.Dispose();
        Image?.Dispose();
        var (pool, layout, setLayout) = (_pool, _layout, _setLayout);
        Pipelines.Destroy(_occlusion, default);
        Pipelines.Destroy(_blur, default);
        Gpu.Defer(() =>
        {
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
    }
}
