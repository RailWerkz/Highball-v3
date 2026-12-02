using System.Numerics;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The glowing line round the selected vehicle, as v2 drew it: its parts' silhouettes drawn flat into a mask at half the picture's size
/// (so nothing under a couple of pixels across makes a line of its own; and whichever way a model's faces wind), then, over the finished
/// picture, a line, a softer line and a faint halo wherever the mask changes nearby (vehicle_outline.frag).
public sealed unsafe class VehicleOutline : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MaskPush
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        public float4 Turn;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlowPush
    {
        public float4 Colour;
        public float4 Params;
        public float4 Size;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    /// Its usual colour (linear: white).
    public static readonly float4 White = new(1f, 1f, 1f, 1f);

    /// Its colour (linear), and whether what's inside the line's filled with it too, see-through (a ghost: WorldRenderer.Ghost).
    public (float4 Colour, bool Filled) Look { get; set; } = (White, false);

    /// How much of a ghost's fill shows.
    private const float Fill = 0.35f;

    private readonly VkPipelineLayout _maskLayout;
    private readonly VkPipeline _mask;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _glowLayout;
    private readonly VkPipeline _glow;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private StorageImage? _image;
    private int2 _size;

    /// Where on the picture the outline is this frame (pixels from its top-left corner; empty for none).
    private (int2 Min, int2 Max) _area;

    /// How far round its parts' origins a vehicle reaches at most (metres: past its couplers, over its roof), and how far round that
    /// the halo reaches (interface units).
    private const float Reach = 6f, HaloReach = 12f;

    public VehicleOutline()
    {
        _maskLayout = Pipelines.Layout(Marshal.SizeOf<MaskPush>());
        using var maskVert = Shader.Load("vehicle_outline_mask.vert");
        using var maskFrag = Shader.Load("vehicle_outline_mask.frag");
        _mask = Pipelines.Create(new PipelineDesc
        {
            Vertex = maskVert, Fragment = maskFrag, Layout = _maskLayout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false, SingleSample = true, DepthFormat = VkFormat.Undefined,
            ColorFormat = VkFormat.R8UNorm,
        });

        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit,
        };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        _glowLayout = Pipelines.Layout(Marshal.SizeOf<GlowPush>(), _setLayout);
        using var fullscreen = Shader.Load("fullscreen.vert");
        using var glowFrag = Shader.Load("vehicle_outline.frag");
        _glow = Pipelines.Create(new PipelineDesc
        {
            Vertex = fullscreen, Fragment = glowFrag, Layout = _glowLayout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false,
            RenderPass = Gpu.PresentPass, ColorFormat = Gpu.SwapchainFormat, Blend = true,
        });
    }

    /// Draws the selected vehicle's silhouette into the mask (parts: draws each of its parts, pushed as it's drawn with its origin from
    /// the camera, w how much of its height it keeps, and its turn, giving where those origins lie: VehicleMeshes.DrawSilhouette), at a
    /// picture this size, interface units this many pixels; nothing selected (or drawn), none. After the world, outside any render pass.
    public void Record(CommandBuffer cmd, int2 size, float scale, Camera camera, bool selected, Func<Action<float4, Quaternion>, (float3 Min, float3 Max)?> parts)
    {
        _area = default;
        if (!selected)
            return;
        Resize(new int2((size.X + 1) / 2, (size.Y + 1) / 2));
        var image = _image!;
        Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
            VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.ColorAttachmentOutputBit, VkAccessFlags.ShaderReadBit, VkAccessFlags.ColorAttachmentWriteBit);
        var color = new VkRenderingAttachmentInfo
        {
            ImageView = image.View,
            ImageLayout = VkImageLayout.General,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
        };
        var rendering = new VkRenderingInfo { RenderArea = new VkRect2D(_size.X, _size.Y), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &color };
        cmd.BeginRendering(in rendering);
        Pipelines.SetViewport(cmd, _size);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _mask);
        var aspect = size.X / (float)Math.Max(size.Y, 1);
        var push = new MaskPush { ViewProjection = camera.ViewProjection(aspect) };
        var bounds = parts((offset, turn) =>
        {
            (push.Offset, push.Turn) = (offset, new float4(turn.X, turn.Y, turn.Z, turn.W));
            cmd.PushConstants(_maskLayout, Stages, ByteSize.Zero, push);
        });
        cmd.EndRendering();
        Gpu.Barrier(cmd, image.VkImage, Subresources.Full(VkImageAspectFlags.ColorBit), VkImageLayout.General, VkImageLayout.General,
            VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.FragmentShaderBit, VkAccessFlags.ColorAttachmentWriteBit, VkAccessFlags.ShaderReadBit);
        if (bounds is var (min, max))
            _area = AreaOf((min + max) * 0.5f, ((max - min) * 0.5f).Length() + Reach, camera, aspect, size, HaloReach * scale + 2f);
    }

    /// The part of a picture a sphere (its centre from the camera, its radius) covers, with a margin (pixels): the whole of it where the
    /// sphere comes near the camera.
    private static (int2, int2) AreaOf(float3 centre, float radius, Camera camera, float aspect, int2 size, float margin)
    {
        var depth = Vector3.Dot(Of(centre), Of(camera.Forward));
        if (depth - radius <= camera.Near * 2f)
            return (new int2(0, 0), size);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var (x, y) = (Vector3.Dot(Of(centre), Of(camera.Right)), Vector3.Dot(Of(centre), Of(camera.Up)));
        var at = new float2((x / (depth * tanY * aspect) * 0.5f + 0.5f) * size.X, (0.5f - y / (depth * tanY) * 0.5f) * size.Y);
        // (A sphere's image is a little larger than its radius over its depth when it's off to the side; the margin covers it.)
        var r = radius / ((depth - radius) * tanY) * 0.5f * size.Y * 1.15f + margin;
        return (new int2(Math.Clamp((int)(at.X - r), 0, size.X), Math.Clamp((int)(at.Y - r), 0, size.Y)),
            new int2(Math.Clamp((int)MathF.Ceiling(at.X + r), 0, size.X), Math.Clamp((int)MathF.Ceiling(at.Y + r), 0, size.Y)));
    }

    private static Vector3 Of(float3 v) => new(v.X, v.Y, v.Z);

    /// Lays the glow over the picture drawn into a rectangle of the screen (pixels). Inside the present pass, before the interface.
    public void Composite(CommandBuffer cmd, int2 at, int2 size, float scale)
    {
        var (lo, hi) = _area;
        if (hi.X <= lo.X || hi.Y <= lo.Y || _image is null)
            return;
        cmd.SetViewport(0, [new VkViewport { X = at.X, Y = at.Y, Width = size.X, Height = size.Y, MinDepth = 0f, MaxDepth = 1f }]);
        cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = at.X + lo.X, Y = at.Y + lo.Y }, Extent = new VkExtent2D(hi.X - lo.X, hi.Y - lo.Y) }]);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _glow);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _glowLayout, 0, [_set], []);
        var breathe = 0.85f + 0.15f * MathF.Sin((float)(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency) * 2.2f);
        var push = new GlowPush
        {
            Colour = Look.Colour, Params = new float4(breathe, scale, at.X, at.Y),
            Size = new float4(1f / Math.Max(size.X, 1), 1f / Math.Max(size.Y, 1), Look.Filled ? Fill : 0f, 0f),
        };
        cmd.PushConstants(_glowLayout, Stages, ByteSize.Zero, push);
        cmd.Draw(3, 1, 0, 0);
        cmd.SetScissor(0, [new VkRect2D(Gpu.Extent.X, Gpu.Extent.Y)]);
    }

    private void Resize(int2 size)
    {
        if (_image is not null && size == _size)
            return;
        var (oldImage, oldPool) = (_image, _pool);
        if (oldImage is not null)
            Gpu.Defer(() =>
            {
                oldImage.Dispose();
                Gpu.Device.DestroyDescriptorPool(oldPool, Gpu.Device.VkAllocator);
            });

        _size = size;
        _image = new StorageImage(Math.Max(size.X, 1), Math.Max(size.Y, 1), 1, VkFormat.R8UNorm, false, false, "outline.mask", drawnTo: true);
        var poolSize = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 };
        var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &poolSize };
        _pool = Gpu.Device.CreateDescriptorPool(in poolInfo, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var imageInfo = new VkDescriptorImageInfo { Sampler = _image.Sampler, ImageView = _image.View, ImageLayout = VkImageLayout.General };
        var write = new VkWriteDescriptorSet { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &imageInfo };
        Gpu.Device.UpdateDescriptorSets([write], []);
    }

    public void Dispose()
    {
        var (image, pool, setLayout) = (_image, _pool, _setLayout);
        Gpu.Defer(() =>
        {
            image?.Dispose();
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
        });
        Pipelines.Destroy(_mask, _maskLayout);
        Pipelines.Destroy(_glow, _glowLayout);
    }
}
