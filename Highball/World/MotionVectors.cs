using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// How the things that move moved since last frame, for temporal anti-aliasing: an image of, at each pixel something moving
/// covers, where that point of it was last frame, as metres from where it is now (w 1 where something moving is seen). The temporal
/// pass adds that to the camera's move, which it knows itself, so the still world reprojects by itself. Nothing moves yet (no trains,
/// no plants in the wind), so it's cleared every frame and left at zero; what moves draws into it once there is any, as v2's did.
public sealed unsafe class MotionVectors : IDisposable
{
    private int2 _size;
    private int _targetVersion = -1;

    /// What the temporal pass reads: xyz the move back to last frame's place, w 1 where something moving is seen.
    public StorageImage? Image { get; private set; }

    private void Resize(RenderTarget target)
    {
        if (target.Size == _size && target.Version == _targetVersion && Image is not null)
            return;

        Gpu.WaitIdle();
        Image?.Dispose();
        (_size, _targetVersion) = (target.Size, target.Version);
        Image = new StorageImage(Math.Max(_size.X, 1), Math.Max(_size.Y, 1), 1, VkFormat.R16G16B16A16SFloat, false, false, "post.motion", drawnTo: true);
    }

    /// Before the world's pass (the target sized for this frame): clears the image, so nothing stale is read.
    public void BeginFrame(CommandBuffer cmd, RenderTarget target)
    {
        Resize(target);
        var image = Image!;

        // The temporal pass last read it; clear it for this frame.
        Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
            VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit);
        var clear = new VkClearColorValue();
        var range = Subresources.Full(VkImageAspectFlags.ColorBit);
        cmd.ClearColorImage(image.VkImage, VkImageLayout.General, &clear, [range]);
    }

    /// After the world's drawn, before the temporal pass.
    public void Record(CommandBuffer cmd)
    {
        Gpu.Barrier(cmd, Image!.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
            VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit);
    }

    public void Dispose() => Image?.Dispose();
}
