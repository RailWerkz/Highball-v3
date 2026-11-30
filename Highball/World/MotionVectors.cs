using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// How the things that move moved since last frame, for temporal anti-aliasing: an image of, at each pixel something moving
/// covers, where that point of it was last frame, as metres from where it is now (w: minus that pixel's depth, so it's taken only
/// where that same thing is still what's seen there). The motion pass (Post/Motion.comp) adds that to the camera's move, so the still
/// world reprojects by itself. And beside it, how little each pixel's history is to be trusted (Reactive: what's laid over the world
/// that changes by itself, exhaust smoke and the heat's bending, a vehicle's glass). Both cleared every frame; the rail vehicles write
/// the motion and their glass the reactive (vehicle.frag, vehicle_glass.frag, through Set: its set at Bind's number), the exhaust the
/// reactive (smoke_apply.comp, its own set).
public sealed unsafe class MotionVectors : IDisposable
{
    private int2 _size;
    private int _targetVersion = -1;
    private VkDescriptorPool _pool;
    private static VkDescriptorSetLayout _setLayout;

    /// What the motion pass reads: xyz the move back to last frame's place, w minus the depth of what moved there.
    public StorageImage? Image { get; private set; }

    /// How little each pixel's history is to be trusted (r: 0 fully to 1 not at all).
    public StorageImage? Reactive { get; private set; }

    /// The set what moves writes the images through (storage images: the motion at binding 0, the reactive at 1, for fragment shaders).
    public VkDescriptorSet Set { get; private set; }

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (_setLayout.IsNull())
            {
                var bindings = stackalloc VkDescriptorSetLayoutBinding[2];
                for (var k = 0; k < 2; k++)
                    bindings[k] = new VkDescriptorSetLayoutBinding
                    {
                        Binding = k, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit,
                    };
                var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 2, Bindings = bindings };
                _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
            }

            return _setLayout;
        }
    }

    private void Resize(RenderTarget target)
    {
        if (target.Size == _size && target.Version == _targetVersion && Image is not null)
            return;

        Gpu.WaitIdle();
        Image?.Dispose();
        Reactive?.Dispose();
        if (!_pool.IsNull())
            Gpu.Device.DestroyDescriptorPool(_pool, Gpu.Device.VkAllocator);
        (_size, _targetVersion) = (target.Size, target.Version);
        Image = new StorageImage(Math.Max(_size.X, 1), Math.Max(_size.Y, 1), 1, VkFormat.R16G16B16A16SFloat, false, false, "post.motion", drawnTo: true);
        Reactive = new StorageImage(Math.Max(_size.X, 1), Math.Max(_size.Y, 1), 1, VkFormat.R32SFloat, false, false, "post.reactive", drawnTo: true);

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        Set = sets[0];
        var written = new VkDescriptorImageInfo { ImageView = Image.View, ImageLayout = VkImageLayout.General };
        var reactive = new VkDescriptorImageInfo { ImageView = Reactive.View, ImageLayout = VkImageLayout.General };
        Gpu.Device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &written },
            new VkWriteDescriptorSet { DstSet = Set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &reactive },
        ], []);
    }

    /// Before the world's pass (the target sized for this frame): clears both images, so nothing stale is read, and readies them for
    /// what writes them (the world's fragment shaders, the exhaust's compute).
    public void BeginFrame(CommandBuffer cmd, RenderTarget target)
    {
        Resize(target);
        foreach (var image in (ReadOnlySpan<StorageImage>)[Image!, Reactive!])
        {
            // The motion pass last read it; clear it for this frame.
            Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
                VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit);
            var clear = new VkClearColorValue();
            var range = Subresources.Full(VkImageAspectFlags.ColorBit);
            cmd.ClearColorImage(image.VkImage, VkImageLayout.General, &clear, [range]);
            Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
                VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkAccessFlags.TransferWriteBit,
                VkAccessFlags.ShaderWriteBit);
        }
    }

    /// The set bound for what's drawn with a layout, at a set's number.
    public void Bind(CommandBuffer cmd, VkPipelineLayout layout, int set) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, set, [Set], []);

    /// After the world's drawn (and what's laid over it), before the motion pass.
    public void Record(CommandBuffer cmd)
    {
        foreach (var image in (ReadOnlySpan<StorageImage>)[Image!, Reactive!])
            Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
                VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkAccessFlags.ShaderWriteBit,
                VkAccessFlags.ShaderReadBit);
    }

    public void Dispose()
    {
        Image?.Dispose();
        Reactive?.Dispose();
        if (!_pool.IsNull())
            Gpu.Device.DestroyDescriptorPool(_pool, Gpu.Device.VkAllocator);
    }
}
