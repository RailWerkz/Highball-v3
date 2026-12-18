using System.Runtime.InteropServices;
using Brutal;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A cab display's screen drawn live (a material named ..._Live_Screen: VehicleMeshes), into an image of its own: whatever draws it
/// draws with ImGui's drawing (Draw: its own draw list, ImGui's fonts, in its pixels, top-left nought), inside ImGui's frame; what's
/// drawn's put in the image after the interface's drawn that frame (Record), its smaller levels made from it, for the vehicle's screen
/// to show from the next. Colours as the interface's (sRGB), laid over each other as ImGui lays them.
public sealed unsafe class LiveScreen : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float2 Scale;
        public float2 Translate;
    }

    public int2 Size { get; }

    /// Whether it's been drawn yet (till then its vehicles' screens show their own art).
    public bool Drawn { get; private set; }

    public VkSampler Sampler { get; }
    public VkImageView View => _view.VkImageView;

    /// The layout its image is kept in.
    public const VkImageLayout Layout = VkImageLayout.General;

    private readonly ImageEx _image;
    private readonly ImageViewEx _view;
    private readonly int _levels;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly ImDrawList* _raw;
    private readonly ImDrawListPtr _list;

    /// Each frame in flight's vertices and indices (a draw a frame at most: the one before last's done with by the time it's used again).
    private readonly BufferEx[] _vertices = new BufferEx[Gpu.FramesInFlight], _indices = new BufferEx[Gpu.FramesInFlight];
    private readonly long[] _vertexRoom = new long[Gpu.FramesInFlight], _indexRoom = new long[Gpu.FramesInFlight];
    private int _next;
    private bool _pending;

    private const VkFormat Format = VkFormat.R8G8B8A8SRGB;

    private static readonly VertexAttribute[] Vertex = [new(0, 2, 0), new(1, 2, 8), new(2, 4, 16, VkFormat.R8G8B8A8UNorm)];

    public LiveScreen(int2 size, string name)
    {
        Size = size;
        _levels = VulkanHelpers.MaxMipLevels(size.X, size.Y);
        _image = Gpu.Allocator.CreateImage(new ImageEx.CreateInfo
        {
            Name = name,
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
            ImageMipLevels = _levels,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        _view = _image.CreateImageView(VkImageViewType._2D, Subresources.Full(VkImageAspectFlags.ColorBit), Gpu.Device.VkAllocator);
        var sampler = Presets.Sampler.SamplerLinearClamped;
        sampler.MaxLod = _levels;
        // (Black past its edges: a model may lay its picture short of its face's edges, under a bezel's lip.)
        (sampler.AddressModeU, sampler.AddressModeV) = (VkSamplerAddressMode.ClampToBorder, VkSamplerAddressMode.ClampToBorder);
        sampler.BorderColor = VkBorderColor.FloatOpaqueBlack;
        sampler.AnisotropyEnable = new Bool32(true);
        sampler.MaxAnisotropy = Gpu.MaxAnisotropy;
        Sampler = Gpu.Device.CreateSampler(in sampler, Gpu.Device.VkAllocator);
        var image = _image.VkImage;
        var levels = _levels;
        Gpu.Submit(cmd => Gpu.Barrier(cmd, image, Subresources.Mips(VkImageAspectFlags.ColorBit, 0, levels, 0), VkImageLayout.Undefined, Layout,
            VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.FragmentShaderBit, VkAccessFlags.None, VkAccessFlags.ShaderReadBit));

        // (ImGui's textures, its fonts', bound as its own renderer binds them: a combined image sampler, set 0.)
        _layout = Pipelines.Layout(Marshal.SizeOf<Push>(), TextureBinding.SetLayout);
        using var vert = Shader.Load("live_screen.vert");
        using var frag = Shader.Load("live_screen.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Attributes = Vertex, Stride = sizeof(ImDrawVert), Cull = VkCullModeFlags.None,
            DepthTest = false, DepthWrite = false, SingleSample = true, DepthFormat = VkFormat.Undefined, ColorFormat = Format, Over = true,
        });

        // (Its draw list ImGui's own kind, sharing the interface's: its fonts, and their texture as ImGui moves it.)
        _raw = (ImDrawList*)NativeMemory.AllocZeroed((nuint)sizeof(ImDrawList));
        _list = new ImDrawListPtr(_raw);
        _list.SetDrawListSharedData(ImGui.GetDrawListSharedData());
    }

    /// Its draw list emptied to draw it afresh (its pixels: from its top-left, Size across), its fonts' texture bound; put in the image
    /// after the interface's drawn this frame. Inside ImGui's frame.
    public ImDrawListPtr Draw()
    {
        _list.ResetForNewFrame();
        _list.PushClipRect(new float2(0f, 0f), new float2(Size.X, Size.Y), false);
        _list.PushTexture(ImGui.GetIO().Fonts.TexRef);
        _pending = true;
        return _list;
    }

    /// What was drawn this frame put in the image, and its smaller levels made from it. After the interface's drawn, outside any
    /// render pass.
    public void Record(CommandBuffer cmd)
    {
        if (!_pending)
            return;
        _pending = false;
        var (vertexCount, indexCount) = (_list.VtxBuffer.Count, _list.IdxBuffer.Count);
        var slot = _next;
        _next = (_next + 1) % _vertices.Length;
        if (vertexCount > 0)
        {
            Fit(ref _vertices[slot], ref _vertexRoom[slot], vertexCount * sizeof(ImDrawVert), VkBufferUsageFlags.VertexBufferBit, "live.vertices");
            Fit(ref _indices[slot], ref _indexRoom[slot], indexCount * sizeof(ushort), VkBufferUsageFlags.IndexBufferBit, "live.indices");
            using (var mapped = _vertices[slot].Map())
                new ReadOnlySpan<byte>((void*)_list.VtxBuffer.Data, vertexCount * sizeof(ImDrawVert)).CopyTo(mapped.AsSpan());
            using (var mapped = _indices[slot].Map())
                new ReadOnlySpan<byte>((void*)_list.IdxBuffer.Data, indexCount * sizeof(ushort)).CopyTo(mapped.AsSpan());
        }

        var full = Subresources.Full(VkImageAspectFlags.ColorBit);
        Gpu.Barrier(cmd, _image.VkImage, full, Layout, Layout, VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkAccessFlags.ShaderReadBit, VkAccessFlags.ColorAttachmentWriteBit);
        var color = new VkRenderingAttachmentInfo
        {
            ImageView = _view.VkImageView,
            ImageLayout = Layout,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
        };
        color.ClearValue.Color.Float32[3] = 1f;
        var rendering = new VkRenderingInfo { RenderArea = new VkRect2D(Size.X, Size.Y), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &color };
        cmd.BeginRendering(in rendering);
        if (vertexCount > 0)
        {
            cmd.SetViewport(0, [new VkViewport { X = 0f, Y = 0f, Width = Size.X, Height = Size.Y, MinDepth = 0f, MaxDepth = 1f }]);
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
            cmd.BindVertexBuffer(0, _vertices[slot].VkBuffer, ByteSize.Zero);
            cmd.BindIndexBuffer(_indices[slot], VkIndexType.UInt16);
            var push = new Push { Scale = new float2(2f / Size.X, 2f / Size.Y), Translate = new float2(-1f, -1f) };
            cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
            var bound = default(nint);
            for (var i = 0; i < _list.CmdBuffer.Count; i++)
            {
                var c = _list.CmdBuffer[i];
                if (c.UserCallback != 0 || c.ElemCount == 0)
                    continue;
                var (x0, y0) = (Math.Max((int)c.ClipRect.X, 0), Math.Max((int)c.ClipRect.Y, 0));
                var (x1, y1) = (Math.Min((int)MathF.Ceiling(c.ClipRect.Z), Size.X), Math.Min((int)MathF.Ceiling(c.ClipRect.W), Size.Y));
                if (x1 <= x0 || y1 <= y0)
                    continue;
                cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = x0, Y = y0 }, Extent = new VkExtent2D(x1 - x0, y1 - y0) }]);
                var texture = (nint)c.GetTexID();
                if (texture != bound)
                {
                    cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [new VkDescriptorSet(texture)], []);
                    bound = texture;
                }

                cmd.DrawIndexed((int)c.ElemCount, 1, (int)c.IdxOffset, (int)c.VtxOffset, 0);
            }
        }

        cmd.EndRendering();
        Levels(cmd);
        Drawn = true;
    }

    /// A buffer made big enough (the one there, if it is (room: its bytes, none for none); else a bigger one, the old let go once its
    /// frames are done).
    private static void Fit(ref BufferEx buffer, ref long room, int bytes, VkBufferUsageFlags usage, string name)
    {
        if (room >= bytes)
            return;
        if (room > 0)
        {
            var old = buffer;
            Gpu.Defer(() => old.Dispose());
        }

        room = Math.Max(bytes * 3L / 2L, 4096L);
        buffer = Buffers.Create(room, usage, MemoryPreference.PreferCpu, name);
    }

    /// Each level below the first made from the one above, by halving; all of them then readable by fragment shaders.
    private void Levels(CommandBuffer cmd)
    {
        var (w, h) = (Size.X, Size.Y);
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [written], [], []);
        for (var level = 1; level < _levels; level++)
        {
            if (level > 1)
            {
                var blitted = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit };
                cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [blitted], [], []);
            }

            var (nw, nh) = (Math.Max(1, w / 2), Math.Max(1, h / 2));
            var blit = new VkImageBlit
            {
                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level - 1, LayerCount = 1 },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, LayerCount = 1 },
            };
            blit.SrcOffsets[1] = new VkOffset3D { X = w, Y = h, Z = 1 };
            blit.DstOffsets[1] = new VkOffset3D { X = nw, Y = nh, Z = 1 };
            cmd.BlitImage(_image.VkImage, Layout, _image.VkImage, Layout, [blit], VkFilter.Linear);
            (w, h) = (nw, nh);
        }

        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit | VkAccessFlags.ColorAttachmentWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None, [done], [], []);
    }

    public void Dispose()
    {
        _list.SetDrawListSharedData(default);
        _list.ClearFreeMemory();
        NativeMemory.Free(_raw);
        Pipelines.Destroy(_pipeline, _layout);
        var (image, view, sampler) = (_image, _view, Sampler);
        var buffers = _vertices.Where((_, k) => _vertexRoom[k] > 0).Concat(_indices.Where((_, k) => _indexRoom[k] > 0)).ToArray();
        Gpu.Defer(() =>
        {
            foreach (var buffer in buffers)
                buffer.Dispose();

            Gpu.Device.DestroySampler(sampler, Gpu.Device.VkAllocator);
            view.Dispose();
            image.Dispose();
        });
    }
}
