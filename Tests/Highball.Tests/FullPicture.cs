using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// A frame's picture at its full size, the interface left out (WorldPicture's way, which makes its own smaller): recorded after the frame's
/// world and taken once the frame's done (OffScreen.Frame waits for it).
internal sealed unsafe class FullPicture
{
    private BufferEx _pixels;
    private int2 _size;

    public void Record(CommandBuffer cmd, WorldRenderer renderer, int2 size)
    {
        _size = size;
        const VkFormat format = VkFormat.R8G8B8A8UNorm;
        var image = Gpu.CreateImage(new ImageEx.CreateInfo
        {
            Name = "test.picture",
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        var range = Subresources.Full(VkImageAspectFlags.ColorBit);
        var view = image.CreateImageView(VkImageViewType._2D, range, Gpu.Device.VkAllocator);
        var pass = Gpu.CreatePresentPass(format, VkImageLayout.TransferSrcOptimal);
        var attachment = view.VkImageView;
        var framebufferInfo = new VkFramebufferCreateInfo { RenderPass = pass, AttachmentCount = 1, Attachments = &attachment, Width = size.X, Height = size.Y, Layers = 1 };
        var framebuffer = Gpu.Device.CreateFramebuffer(in framebufferInfo, Gpu.Device.VkAllocator);
        var clear = new VkClearValue();
        var begin = new VkRenderPassBeginInfo { RenderPass = pass, Framebuffer = framebuffer, RenderArea = new VkRect2D(size.X, size.Y), ClearValueCount = 1, ClearValues = &clear };
        cmd.BeginRenderPass(in begin, VkSubpassContents.Inline);
        renderer.CompositePlain(cmd, size);
        cmd.EndRenderPass();
        Gpu.Barrier(cmd, image.VkImage, range, VkImageLayout.TransferSrcOptimal, VkImageLayout.TransferSrcOptimal,
            VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ColorAttachmentWriteBit, VkAccessFlags.TransferReadBit);
        _pixels = Buffers.Create((long)size.X * size.Y * 4, VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferCpu, "test.picture.pixels");
        var region = new VkBufferImageCopy
        {
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
            ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
        };
        cmd.CopyImageToBuffer(image.VkImage, VkImageLayout.TransferSrcOptimal, _pixels.VkBuffer, [region]);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyFramebuffer(framebuffer, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyRenderPass(pass, Gpu.Device.VkAllocator);
            view.Dispose();
            image.Dispose();
        });
    }

    /// Its pixels, RGBA8.
    public byte[] Take()
    {
        var pixels = new byte[_size.X * _size.Y * 4];
        Buffers.Invalidate(_pixels);
        using (var mapped = _pixels.Map())
            mapped.AsSpan()[..pixels.Length].CopyTo(pixels);
        _pixels.Dispose();
        return pixels;
    }
}
