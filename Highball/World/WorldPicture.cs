using System.Buffers.Binary;
using System.IO.Compression;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A picture of the world as it's on the screen, the interface left out, for a world save: asked for (Want), drawn once more into an
/// image of its own after the frame's world is (Record), and taken from the GPU a few frames later (Take), so no frame waits for it.
public sealed unsafe class WorldPicture : IDisposable
{
    /// The most across it's drawn (halved after, so what's fine in it stays smooth).
    private const int Most = 2560;

    private bool _wanted;
    private Taken? _taken;
    private int _frames;

    /// What was drawn, on its way from the GPU: its size, whether its red's third, and what's holding it.
    private sealed record Taken(int2 Size, bool BlueFirst, BufferEx Pixels);

    public void Want()
    {
        _wanted = true;
        Drop();
    }

    /// After the frame's world is drawn, outside any pass.
    public void Record(CommandBuffer cmd, WorldRenderer renderer, int2 screen)
    {
        if (_taken is not null)
            _frames++;
        if (!_wanted)
            return;
        _wanted = false;
        var share = Math.Min((double)Most / screen.X, 1.0);
        var size = new int2(Math.Max((int)(screen.X * share) / 2, 1) * 2, Math.Max((int)(screen.Y * share) / 2, 1) * 2);
        var format = Gpu.SwapchainFormat;
        var image = Gpu.CreateImage(new ImageEx.CreateInfo
        {
            Name = "world.picture",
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
        clear.Color.Float32 = new float4(0f, 0f, 0f, 1f);
        var begin = new VkRenderPassBeginInfo { RenderPass = pass, Framebuffer = framebuffer, RenderArea = new VkRect2D(size.X, size.Y), ClearValueCount = 1, ClearValues = &clear };
        cmd.BeginRenderPass(in begin, VkSubpassContents.Inline);
        renderer.CompositePlain(cmd, size);
        cmd.EndRenderPass();
        Gpu.Barrier(cmd, image.VkImage, range, VkImageLayout.TransferSrcOptimal, VkImageLayout.TransferSrcOptimal,
            VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ColorAttachmentWriteBit, VkAccessFlags.TransferReadBit);
        var pixels = Buffers.Create((long)size.X * size.Y * 4, VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferCpu, "world.picture.pixels");
        var region = new VkBufferImageCopy
        {
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
            ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
        };
        cmd.CopyImageToBuffer(image.VkImage, VkImageLayout.TransferSrcOptimal, pixels.VkBuffer, [region]);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyFramebuffer(framebuffer, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyRenderPass(pass, Gpu.Device.VkAllocator);
            view.Dispose();
            image.Dispose();
        });
        (_taken, _frames) = (new Taken(size, format == VkFormat.B8G8R8A8UNorm, pixels), 0);
    }

    /// The picture as it came, once the GPU's done with it (none: not yet, or none wanted): its size and its pixels, to be made a file
    /// of (Png), off the main thread.
    public (int2 Size, bool BlueFirst, byte[] Pixels)? Take()
    {
        if (_taken is not { } taken || _frames <= Gpu.FramesInFlight)
            return null;
        var pixels = new byte[taken.Size.X * taken.Size.Y * 4];
        Buffers.Invalidate(taken.Pixels);
        using (var mapped = taken.Pixels.Map())
            mapped.AsSpan()[..pixels.Length].CopyTo(pixels);
        Drop();
        return (taken.Size, taken.BlueFirst, pixels);
    }

    private void Drop()
    {
        if (_taken is { } taken)
            Gpu.Defer(taken.Pixels.Dispose);
        _taken = null;
    }

    public void Dispose()
    {
        _wanted = false;
        Drop();
    }

    /// A picture's file (PNG), half its size.
    public static byte[] Png((int2 Size, bool BlueFirst, byte[] Pixels) picture)
    {
        var (size, blueFirst, from) = picture;
        var (width, height, row) = (size.X / 2, size.Y / 2, size.X * 4);
        var raw = new byte[height * (width * 3 + 1)];
        for (var y = 0; y < height; y++)
        {
            var to = y * (width * 3 + 1) + 1;
            for (var x = 0; x < width; x++, to += 3)
            {
                var at = y * 2 * row + x * 8;
                for (var c = 0; c < 3; c++)
                {
                    var i = at + (blueFirst ? 2 - c : c);
                    raw[to + c] = (byte)((from[i] + from[i + 4] + from[i + row] + from[i + row + 4] + 2) / 4);
                }
            }
        }

        // (Each row told as what it differs from the one over it by (PNG's filter 2), which deflates smaller.)
        var line = width * 3 + 1;
        for (var y = height - 1; y >= 0; y--)
        {
            raw[y * line] = 2;
            if (y > 0)
                for (var x = 1; x < line; x++)
                    raw[y * line + x] -= raw[(y - 1) * line + x];
        }

        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        (head[8], head[9]) = (8, 2);
        Chunk(file, "IHDR"u8, head);
        using (var packed = new MemoryStream())
        {
            using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, true))
                deflate.Write(raw);
            Chunk(file, "IDAT"u8, packed.ToArray());
        }

        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> data)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        file.Write(four);
        file.Write(kind);
        file.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(four, ~Crc(data, Crc(kind, 0xFFFFFFFF)));
        file.Write(four);
    }

    private static uint Crc(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return crc;
    }
}
